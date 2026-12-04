using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Schema;
using Atrium.Data;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.QuickSql;
using Atrium.Security;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Proves the tenant isolation guarantees against a live database, because mandatory filters, write
/// guards, and tracked saves cannot be observed through a mocked ORM.
/// </summary>
public sealed class AtriumDataIsolationTests : IDisposable
{
    readonly string _hostDatabase = TempPath();
    readonly string _tenantDatabase = TempPath();

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var path in new[] { _hostDatabase, _tenantDatabase })
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task Reads_AreRestrictedToTheAmbientTenant()
    {
        using var provider = await BuildProviderAsync();
        await InsertAsync(provider, 1, "tenant-one");
        await InsertAsync(provider, 2, "tenant-two");
        await InsertAsync(provider, null, "host");

        Assert.Equal(new[] { "tenant-one" }, await ReadTitlesAsync(provider, 1));
        Assert.Equal(new[] { "tenant-two" }, await ReadTitlesAsync(provider, 2));
        Assert.Equal(new[] { "host" }, await ReadTitlesAsync(provider, null));
    }

    [Fact]
    public async Task HostScope_CannotSeeTenantRows()
    {
        using var provider = await BuildProviderAsync();
        await InsertAsync(provider, 1, "tenant-one");

        Assert.Empty(await ReadTitlesAsync(provider, null));
    }

    [Fact]
    public async Task MandatoryTenantFilter_CannotBeIgnored()
    {
        using var provider = await BuildProviderAsync();
        await InsertAsync(provider, 1, "tenant-one");

        // The tenant predicate is not one the caller may drop, so the API refuses the request outright.
        var exception = await Assert.ThrowsAsync<QuickSqlException>(async () =>
            await QueryAsync(provider, 2, session => session.Orm.Select<TestDoc>()
                .IgnoreQueryFilters()
                .ToListAsync()));
        Assert.Contains("mandatory", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ChainedUpdate_CannotReachAnotherTenant()
    {
        using var provider = await BuildProviderAsync();
        await InsertAsync(provider, 1, "keep");
        await InsertAsync(provider, 2, "target");

        await ExecuteAsync(provider, 1, session => session.Orm
            .Update<TestDoc>()
            .Set(doc => doc.Title, "hijacked")
            .Where(static _ => true)
            .ExecuteAffrowsAsync());

        Assert.Equal(new[] { "hijacked" }, await ReadTitlesAsync(provider, 1));
        Assert.Equal(new[] { "target" }, await ReadTitlesAsync(provider, 2));
    }

    [Fact]
    public async Task ChainedDelete_CannotReachAnotherTenant()
    {
        using var provider = await BuildProviderAsync();
        await InsertAsync(provider, 1, "mine");
        await InsertAsync(provider, 2, "theirs");

        // Soft delete keeps the row physical, so "cannot reach" means the other tenant stays readable.
        await ExecuteAsync(provider, 1, session => session.Orm
            .Delete<TestDoc>()
            .Where(static _ => true)
            .ExecuteAffrowsAsync());

        Assert.Empty(await ReadTitlesAsync(provider, 1));
        Assert.Equal(new[] { "theirs" }, await ReadTitlesAsync(provider, 2));
    }

    [Fact]
    public async Task Insert_AssignsTenantAndAuditColumnsFromContext()
    {
        using var provider = await BuildProviderAsync(new TestCurrentUser(id: "user-9", userName: "ada"));
        await InsertAsync(provider, 3, "auto");

        var row = Assert.Single(await ReadDocsAsync(provider, 3));
        Assert.Equal(3L, row.TenantId);
        Assert.Equal("user-9", row.CreatorId);
        Assert.NotEqual(default, row.CreationTime);
    }

    [Fact]
    public async Task Insert_ForAnotherTenantIsRefused()
    {
        using var provider = await BuildProviderAsync();

        var exception = await Assert.ThrowsAsync<AtriumTenantIsolationException>(() =>
            ExecuteAsync(provider, 1, session => session.Orm
                .Insert(new TestDoc { Title = "smuggled", TenantId = 2 })
                .ExecuteAffrowsAsync()));

        Assert.Contains("another tenant", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TrackedSave_CannotMoveARowAcrossTenants()
    {
        // Global filters do not cover SaveChanges, so the entity path carries its own guard.
        using var provider = await BuildProviderAsync();
        await InsertAsync(provider, 1, "owned-by-one");
        var tracked = (await ReadDocsAsync(provider, 1)).Single();

        await Assert.ThrowsAsync<AtriumTenantIsolationException>(() => ExecuteAsync(provider, 2, session =>
        {
            var context = session.Context();
            context.Docs.Update(tracked);
            return context.SaveChangesAsync();
        }));

        Assert.Equal(new[] { "owned-by-one" }, await ReadTitlesAsync(provider, 1));
    }

    [Fact]
    public async Task TrackedInsert_StampsTenantAndCreationAudit()
    {
        using var provider = await BuildProviderAsync(new TestCurrentUser(id: "user-4"));
        await ExecuteAsync(provider, 5, session =>
        {
            var context = session.Context();
            context.Docs.Add(new TestDoc { Title = "tracked" });
            return context.SaveChangesAsync();
        });

        var row = Assert.Single(await ReadDocsAsync(provider, 5));
        Assert.Equal(5L, row.TenantId);
        Assert.Equal("user-4", row.CreatorId);
        Assert.NotEqual(default, row.CreationTime);
    }

    [Fact]
    public async Task TrackedUpdate_StampsModificationAuditBeforeDirtyDetection()
    {
        using var provider = await BuildProviderAsync(new TestCurrentUser(id: "user-6"));
        await InsertAsync(provider, 1, "before");
        await ExecuteAsync(provider, 1, async session =>
        {
            var context = session.Context();
            var doc = await context.Docs.Where(static row => row.Title == "before").FirstAsync();
            doc!.Title = "after";
            await context.SaveChangesAsync();
        });

        var row = Assert.Single(await ReadDocsAsync(provider, 1));
        Assert.Equal("after", row.Title);
        Assert.Equal("user-6", row.ModifierId);
        Assert.NotNull(row.ModificationTime);
    }

    [Fact]
    public async Task SoftDelete_HidesRowsAndKeepsThemPhysical()
    {
        using var provider = await BuildProviderAsync();
        await InsertAsync(provider, 1, "doomed");
        await ExecuteAsync(provider, 1, async session =>
        {
            var doc = (await session.Orm.Select<TestDoc>().ToListAsync()).Single();
            await session.Orm.Delete(doc).ExecuteAffrowsAsync();
        });

        Assert.Empty(await ReadTitlesAsync(provider, 1));

        // Soft delete filtering is bypassable on purpose; administration needs the row back.
        var survivors = await QueryAsync(provider, 1, session => session.Orm
            .Select<TestDoc>()
            .IgnoreQueryFilter<ISoftDelete>()
            .ToListAsync());
        var survivor = Assert.Single(survivors);
        Assert.True(survivor.IsDeleted);
        Assert.NotNull(survivor.DeletedAt);
    }

    [Fact]
    public async Task DatabasePerTenant_RoutesWritesToTheTenantDatabase()
    {
        using var provider = await BuildProviderAsync(databasePerTenant: true);
        await InsertAsync(provider, 2, "in-tenant-database");
        await InsertAsync(provider, 1, "in-host-database");

        Assert.Equal(new[] { "in-host-database" }, await ReadTitlesAsync(provider, 1));
        Assert.Equal(new[] { "in-tenant-database" }, await ReadTitlesAsync(provider, 2));
        Assert.Equal(
            new[] { "in-tenant-database" },
            await ReadColumnAsync(_tenantDatabase, "SELECT \"Title\" FROM \"TestDoc\" WHERE \"TenantId\" = 2"));
        Assert.Equal(
            new[] { "in-host-database" },
            await ReadColumnAsync(_hostDatabase, "SELECT \"Title\" FROM \"TestDoc\" WHERE \"TenantId\" = 1"));
    }

    [Fact]
    public async Task DatabasePerTenant_WithoutConfiguredConnectionFailsClosed()
    {
        using var provider = await BuildProviderAsync(
            databasePerTenant: true,
            omitTenantConnectionString: true);

        // Falling back to the host database would read one tenant's rows for another, so it must throw.
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => ReadTitlesAsync(provider, 2));
        Assert.Contains("tenantdb", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TrackedUpdate_ConflictIsReportedRatherThanOverwritten()
    {
        using var provider = await BuildProviderAsync();
        await InsertAsync(provider, 1, "versioned");
        var first = (await ReadDocsAsync(provider, 1)).Single();
        var second = (await ReadDocsAsync(provider, 1)).Single();
        second.Title = "conflict";

        await ExecuteAsync(provider, 1, session =>
        {
            var context = session.Context();
            context.Docs.Update(first);
            return context.SaveChangesAsync();
        });

        // Both sessions loaded the same snapshot, so the loser must not overwrite it unnoticed.
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ExecuteAsync(provider, 1, session =>
        {
            var context = session.Context();
            context.Docs.Update(second);
            return context.SaveChangesAsync();
        }));
    }

    [Fact]
    public async Task TrackedUpdate_HostOwnedRowFromTenantScopeIsRefused()
    {
        using var provider = await BuildProviderAsync();
        await InsertAsync(provider, null, "shared-config");
        var hostRow = (await ReadDocsAsync(provider, null)).Single();

        await Assert.ThrowsAsync<AtriumTenantIsolationException>(() => ExecuteAsync(provider, 1, session =>
        {
            var context = session.Context();
            context.Docs.Update(hostRow);
            return context.SaveChangesAsync();
        }));
    }

    [Fact]
    public async Task BulkUpdateOfForeignTenantRowIsRefused()
    {
        // Bulk writes bypass query filters, so the guard runs on the entity columns instead.
        using var provider = await BuildProviderAsync();
        await InsertAsync(provider, 1, "owned-by-one");
        var foreign = (await ReadDocsAsync(provider, 1)).Single();

        await Assert.ThrowsAsync<AtriumTenantIsolationException>(() => ExecuteAsync(provider, 2, session =>
            session.Orm.UpdateRange([foreign]).ExecuteBulkAsync()));

        Assert.Equal(new[] { "owned-by-one" }, await ReadTitlesAsync(provider, 1));
    }

    [Fact]
    public async Task RawSqlDoesNotInheritTheTenantFilter()
    {
        using var provider = await BuildProviderAsync();
        await InsertAsync(provider, 1, "one");
        await InsertAsync(provider, 2, "two");

        // This is the boundary the framework cannot close: hand written SQL carries no ambient
        // predicate, so any statement touching tenant tables must name the tenant itself.
        var rows = await QueryAsync(provider, 1, session => session.Orm.Ado
            .QueryAsync<RawTitle>("SELECT \"Title\" FROM \"TestDoc\""));
        Assert.Equal(new[] { "one", "two" }, rows.Select(static row => row.Title).OrderBy(static value => value).ToArray());

        await ExecuteAsync(provider, 1, session => session.Orm.Ado
            .ExecuteNonQueryAsync("UPDATE \"TestDoc\" SET \"Title\" = @title", new { title = "flattened" }));
        Assert.Equal(new[] { "flattened" }, await ReadTitlesAsync(provider, 1));
        Assert.Equal(new[] { "flattened" }, await ReadTitlesAsync(provider, 2));
    }

    [Fact]
    public async Task RawSqlWithExplicitTenantPredicateStaysScoped()
    {
        using var provider = await BuildProviderAsync();
        await InsertAsync(provider, 1, "one");
        await InsertAsync(provider, 2, "two");

        await ExecuteAsync(provider, 1, session => session.Orm.Ado.ExecuteNonQueryAsync(
            "UPDATE \"TestDoc\" SET \"Title\" = @title WHERE \"TenantId\" = @tenantId",
            new { title = "scoped", tenantId = 1 }));

        Assert.Equal(new[] { "scoped" }, await ReadTitlesAsync(provider, 1));
        Assert.Equal(new[] { "two" }, await ReadTitlesAsync(provider, 2));
    }

    sealed class RawTitle
    {
        public string Title { get; set; } = string.Empty;
    }

    [Fact]
    public async Task CrossTenantScope_ReadsAcrossTenantsAndRecordsThePurpose()
    {
        var logs = new CollectingLogger();
        using var provider = await BuildProviderAsync(logger: logs);
        await InsertAsync(provider, 1, "one");
        await InsertAsync(provider, 2, "two");

        var scope = provider.GetRequiredService<IAtriumCrossTenantScope>();
        var titles = await scope.RunAsync(
            "host-administration",
            async (session, _) =>
            {
                var rows = await session.Orm.Select<TestDoc>().OrderBy(static row => row.Title).ToListAsync();
                return rows.Select(static row => row.Title).ToArray();
            });

        Assert.Equal(new[] { "one", "two" }, titles);
        Assert.Contains(logs.Messages, static message => message.Contains("host-administration", StringComparison.Ordinal));
        Assert.False(AtriumCrossTenantAccess.IsActive);

        // Ordinary scopes keep their filter, so leaving the scope restores isolation.
        Assert.Equal(new[] { "one" }, await ReadTitlesAsync(provider, 1));
    }

    [Fact]
    public async Task CrossTenantScope_SuspendsTheWriteGuardOnlyForTheDeclaredFlow()
    {
        using var provider = await BuildProviderAsync();
        await InsertAsync(provider, 1, "owned-by-one");
        var row = (await ReadDocsAsync(provider, 1)).Single();

        var scope = provider.GetRequiredService<IAtriumCrossTenantScope>();
        await scope.RunAsync("migration", async (session, _) =>
        {
            var context = new TestDataDbContext(session.Orm, session.Services);
            context.Docs.Update(row);
            await context.SaveChangesAsync();
        });

        var updated = (await ReadDocsAsync(provider, 1)).Single();
        Assert.Equal("owned-by-one", updated.Title);
        Assert.NotNull(updated.ModificationTime);
    }

    [Fact]
    public async Task CrossTenantScope_RejectsBlankPurposeAndReentrancy()
    {
        using var provider = await BuildProviderAsync();
        var scope = provider.GetRequiredService<IAtriumCrossTenantScope>();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            scope.RunAsync(" ", (_, _) => ValueTask.CompletedTask).AsTask());

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await scope.RunAsync("outer", async (_, _) =>
            {
                Assert.True(AtriumCrossTenantAccess.IsActive);
                await scope.RunAsync("inner", (_, _) => ValueTask.CompletedTask);
            });
        });
    }

    [Fact]
    public async Task CrossTenantScope_ForUnknownTenantFailsClosed()
    {
        using var provider = await BuildProviderAsync();
        var scope = provider.GetRequiredService<IAtriumCrossTenantScope>();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.RunForTenantAsync(
            "provision",
            new TenantInfo(9999, "ghost", "Ghost"),
            (_, _) => ValueTask.CompletedTask).AsTask());

        Assert.Contains("9999", exception.Message, StringComparison.Ordinal);
    }

    sealed class CollectingLogger : Microsoft.Extensions.Logging.ILogger<AtriumCrossTenantScope>
    {
        readonly System.Collections.Concurrent.ConcurrentBag<string> messages = [];

        public IReadOnlyCollection<string> Messages => messages;

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => new NullScope();

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel,
            Microsoft.Extensions.Logging.EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => messages.Add(formatter(state, exception));

        sealed class NullScope : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    static string TempPath() => Path.Combine(Path.GetTempPath(), $"atrium-{Guid.NewGuid():N}.db");

    static void TryDelete(string path)
    {
        // SQLite pooling can hold the file briefly after ClearAllPools, and these databases are throwaway.
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }

                return;
            }
            catch (IOException)
            {
                Thread.Sleep(50);
            }
        }
    }

    async Task<ServiceProvider> BuildProviderAsync(
        ICurrentUser? currentUser = null,
        bool databasePerTenant = false,
        bool omitTenantConnectionString = false,
        CollectingLogger? logger = null)
    {
        var services = new ServiceCollection();
        services.AddAtriumApplication<DataHostModule>();
        services.AddLogging();
        services.AddSingleton<IQuickSqlSchemaContributor, TestDocSchemaContributor>();
        services.AddSingleton<IAtriumCrossTenantScope, AtriumCrossTenantScope>();
        if (logger is not null)
        {
            services.AddSingleton<Microsoft.Extensions.Logging.ILogger<AtriumCrossTenantScope>>(logger);
        }
        services.Configure<AtriumMultiTenancyOptions>(options =>
        {
            options.Tenants.Add(new TenantDefinition { Id = 1, Key = "tenant-one", Name = "Tenant One" });
            options.Tenants.Add(new TenantDefinition { Id = 3, Key = "tenant-three", Name = "Tenant Three" });
            options.Tenants.Add(new TenantDefinition { Id = 5, Key = "tenant-five", Name = "Tenant Five" });
            options.Tenants.Add(new TenantDefinition
            {
                Id = 2,
                Key = "tenant-two",
                Name = "Tenant Two",
                StorageMode = databasePerTenant
                    ? TenantStorageMode.DatabasePerTenant
                    : TenantStorageMode.SharedDatabase,
                ConnectionStringName = databasePerTenant ? "tenantdb" : null,
            });
        });

        var tenantDatabase = _tenantDatabase;
        services.Configure<AtriumQuickSqlOptions>(options =>
        {
            if (databasePerTenant && !omitTenantConnectionString)
            {
                options.TenantConnectionStrings["tenantdb"] = $"Data Source={tenantDatabase}";
            }
        });

        services.AddAtriumQuickSqlOrm(DbKind.Sqlite, $"Data Source={_hostDatabase}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });

        if (currentUser is not null)
        {
            services.AddSingleton(currentUser);
        }

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await AtriumQuickSqlSchema.SyncStructureAsync(provider);
        if (databasePerTenant && !omitTenantConnectionString)
        {
            // Each dedicated database needs the same shape, and the ambient tenant picks the target.
            await SyncStructureInTenantAsync(provider, 2);
        }

        return provider;
    }

    static async Task SyncStructureInTenantAsync(ServiceProvider provider, long tenantId)
    {
        var tenant = await RequireTenantAsync(provider, tenantId);
        using (provider.GetRequiredService<ICurrentTenant>().Change(tenant))
        {
            await AtriumQuickSqlSchema.SyncStructureAsync(provider);
        }
    }

    static Task InsertAsync(ServiceProvider provider, long? tenantId, string title)
        => ExecuteAsync(provider, tenantId, session => session.Orm
            .Insert(new TestDoc { Title = title })
            .ExecuteAffrowsAsync());

    static async Task<string[]> ReadTitlesAsync(ServiceProvider provider, long? tenantId)
    {
        var rows = await QueryAsync(provider, tenantId, async session => await session.Orm
            .Select<TestDoc>()
            .OrderBy(static row => row.Title)
            .ToListAsync());
        return [.. rows.Select(static row => row.Title)];
    }

    static Task<List<TestDoc>> ReadDocsAsync(ServiceProvider provider, long? tenantId)
        => QueryAsync(provider, tenantId, session => session.Orm
            .Select<TestDoc>()
            .OrderBy(static row => row.Id)
            .ToListAsync());

    static async Task ExecuteAsync(ServiceProvider provider, long? tenantId, Func<Session, Task> action)
        => await QueryAsync<object?>(provider, tenantId, async session =>
        {
            await action(session);
            return null;
        });

    /// <summary>
    /// Runs one action with the tenant applied to the scope. The tenant record comes from the store, the
    /// same way the request pipeline obtains it, so a dedicated tenant database routes correctly.
    /// </summary>
    static async Task<T> QueryAsync<T>(
        ServiceProvider provider,
        long? tenantId,
        Func<Session, Task<T>> action)
    {
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var tenant = tenantId is { } id ? await RequireTenantAsync(provider, id) : null;
        using (services.GetRequiredService<ICurrentTenant>().Change(tenant))
        {
            // The ORM resolves inside the tenant scope because its AfterBuild wiring reads the ambient
            // tenant, and QuickSql registers it as scoped.
            return await action(new Session(services.GetRequiredService<QuickSqlOrm>(), services));
        }
    }

    static async Task<TenantInfo> RequireTenantAsync(ServiceProvider provider, long tenantId)
        => await provider.GetRequiredService<ITenantStore>().FindByIdAsync(tenantId, TestContext.Current.CancellationToken)
            ?? throw new InvalidOperationException($"Tenant {tenantId} is not registered.");

    static async Task<string[]> ReadColumnAsync(string databasePath, string sql)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={databasePath}");
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        var values = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return [.. values];
    }

    readonly record struct Session(QuickSqlOrm Orm, IServiceProvider Services)
    {
        public TestDataDbContext Context() => new(Orm, Services);
    }

    [DependsOn(typeof(AtriumQuickSqlModule), typeof(AtriumMultiTenancyModule))]
    sealed class DataHostModule : AtriumModule;

    [Fact]
    public async Task TenantScopedSessionKeepsIsolation()
    {
        using var provider = await BuildProviderAsync();
        await InsertAsync(provider, 1, "owned-by-one");
        await InsertAsync(provider, 3, "owned-by-three");

        var tenantOne = await RequireTenantAsync(provider, 1);
        var scope = provider.GetRequiredService<IAtriumCrossTenantScope>();
        var titles = await scope.RunForTenantAsync<string[]>(
            "per-tenant-job",
            tenantOne,
            async (session, _) =>
            {
                var rows = await session.Orm.Select<TestDoc>().ToListAsync();
                return rows.Select(static row => row.Title).ToArray();
            });

        // This overload used to enter the unscoped flow, which suspended both the mandatory tenant filter and
        // the write guard — a job named "for one tenant" could read and rewrite every tenant's rows. Only
        // RunAsync may do that, and it logs a warning when it does.
        Assert.Equal(["owned-by-one"], titles);
    }
}
