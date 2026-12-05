using System.Globalization;
using System.Linq.Expressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Schema;
using Atrium.AuditLogging;
using Atrium.Authorization;
using Atrium.Identity;
using Atrium.Idempotency.QuickSql;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.QuickSql;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Proves the retention pass against a live database: what it removes, what it has to keep, and that it
/// reaches the rows of every tenant, including those that keep a database of their own.
/// </summary>
public sealed class AtriumRetentionTests : IDisposable
{
    static readonly TenantInfo TenantOne = new(1, "tenant-one", "Tenant One");
    static readonly TenantInfo TenantTwo = new(2, "tenant-two", "Tenant Two");
    static readonly TenantInfo TenantThree = new(
        3,
        "tenant-three",
        "Tenant Three",
        TenantStorageMode.DatabasePerTenant,
        "tenantdb");

    /// <summary>The application name the audit participant prunes by, so a neighbor's trail is provably untouched.</summary>
    const string Application = "atrium-retention-test";

    readonly string _database = Path.Combine(Path.GetTempPath(), $"atrium-retention-{Guid.NewGuid():N}.db");
    readonly TestTimeProvider _clock = new(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero));
    long _nextId = 100;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var path in new[] { _database, _database + ".tenant.db" })
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task Pass_RemovesIdempotencyRecordsOnceExpiredAndKeepsTheRest()
    {
        using var provider = Build();
        var now = _clock.GetUtcNow().UtcDateTime;
        await InsertAsync(
            provider,
            null,
            Record("expired-minute", now.AddMinutes(-1)),
            Record("expired-hours", now.AddHours(-3)),
            Record("live", now.AddHours(1)));

        Assert.Equal(2, await RunAsync(provider));
        Assert.Equal(["live"], await ReadAsync<AtriumIdempotencyRecord, string>(provider, null, static record => record.Id));
    }

    [Fact]
    public async Task IdempotencyGracePeriod_KeepsRecordsUntilItHasElapsed()
    {
        using var provider = Build(after: services => services.PostConfigure<AtriumRetentionOptions>(
            options => options.IdempotencyGracePeriod = TimeSpan.FromHours(1)));
        var now = _clock.GetUtcNow().UtcDateTime;
        await InsertAsync(
            provider,
            null,
            Record("still-in-grace", now.AddMinutes(-30)),
            Record("past-the-grace", now.AddHours(-2)));

        Assert.Equal(1, await RunAsync(provider));
        Assert.Equal(["still-in-grace"], await ReadAsync<AtriumIdempotencyRecord, string>(provider, null, static record => record.Id));
    }

    [Fact]
    public async Task Pass_RemovesDeadRefreshTokensOfEveryTenantOnlyAfterTheGracePeriod()
    {
        using var provider = Build();
        var now = _clock.GetUtcNow().UtcDateTime;
        await InsertAsync(
            provider,
            TenantOne,
            Token(TenantOne.Id, "t1-long-dead", now.AddDays(-30)),
            Token(TenantOne.Id, "t1-recently-dead", now.AddDays(-2)));
        await InsertAsync(
            provider,
            TenantTwo,
            Token(TenantTwo.Id, "t2-revoked-long-ago", now.AddDays(-20), revokedAt: now.AddDays(-20)),
            Token(TenantTwo.Id, "t2-revoked-recently", now.AddDays(-20), revokedAt: now.AddDays(-1)));
        await InsertAsync(provider, null, Token(null, "host-live", now.AddDays(5)));

        // Expired long ago and revoked long ago are both gone, in both tenants. A token that died a moment
        // ago, or that was revoked a moment ago however long it had been expired, is still the evidence of
        // what happened to it.
        Assert.Equal(2, await RunAsync(provider));
        Assert.Equal(
            ["host-live", "t1-recently-dead", "t2-revoked-recently"],
            await ReadAsync<AtriumRefreshToken, string>(provider, null, static token => token.TokenHash));
    }

    [Fact]
    public async Task AuditLogs_AreKeptUntilARetentionIsSet_ThenGoTogetherWithTheirChildRows()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var roots = new[]
        {
            new AtriumAuditLogRecord { Id = 1, TenantId = TenantOne.Id, Application = Application, Action = "Docs.Write", ExecutionTime = now.AddDays(-40) },
            new AtriumAuditLogRecord { Id = 2, TenantId = TenantOne.Id, Application = Application, Action = "Docs.Read", ExecutionTime = now.AddDays(-2) },
            new AtriumAuditLogRecord { Id = 3, TenantId = TenantOne.Id, Application = "neighbour-app", Action = "Docs.Write", ExecutionTime = now.AddDays(-40) },
        };

        using (var provider = Build())
        {
            await SeedAuditAsync(provider, roots);

            // Deleting an audit trail is a decision: with no retention configured the pass leaves every row.
            Assert.Equal(0, await RunAsync(provider));
            Assert.Equal([1L, 2L, 3L], await ReadAsync<AtriumAuditLogRecord, long>(provider, null, static record => record.Id));
        }

        using var keeping = Build(after: services => services.PostConfigure<AtriumRetentionOptions>(
            options => options.AuditLogRetention = TimeSpan.FromDays(30)));
        Assert.Equal(1, await RunAsync(keeping));

        // Root 3 is older than the retention but belongs to another application sharing the table, which
        // chose to keep its trail. Pruning a neighbor's audit history is not this application's decision.
        Assert.Equal([2L, 3L], await ReadAsync<AtriumAuditLogRecord, long>(keeping, null, static record => record.Id));
        Assert.Equal([12L, 13L], await ReadAsync<AtriumAuditLogActionRecord, long>(keeping, null, static row => row.Id));
        Assert.Equal([22L, 23L], await ReadAsync<AtriumAuditLogChangeRecord, long>(keeping, null, static row => row.Id));
        Assert.Equal([32L, 33L], await ReadAsync<AtriumAuditLogErrorRecord, long>(keeping, null, static row => row.Id));
    }

    [Fact]
    public async Task ANullGracePeriod_StopsThatKindOfCleanupAlone()
    {
        // One operator's garbage is another's forensic trail. Each kind has its own switch, and turning one
        // off must not silence the others that share the schedule.
        using var provider = Build(after: services => services.PostConfigure<AtriumRetentionOptions>(options =>
        {
            options.IdempotencyGracePeriod = null;
            options.RefreshTokenGracePeriod = TimeSpan.FromDays(14);
        }));
        var now = _clock.GetUtcNow().UtcDateTime;
        await InsertAsync(provider, null, Record("kept", now.AddMinutes(-1)));
        await InsertAsync(provider, TenantOne, Token(TenantOne.Id, "dropped", now.AddDays(-30)));

        Assert.Equal(1, await RunAsync(provider));
        Assert.Equal(["kept"], await ReadAsync<AtriumIdempotencyRecord, string>(provider, null, static record => record.Id));
        Assert.Equal([], await ReadAsync<AtriumRefreshToken, string>(provider, null, static token => token.TokenHash));
    }

    [Fact]
    public async Task Pass_LeavesIdempotencyRecordsWhoseOperationIsStillRunning()
    {
        // An in-progress row holds a live lease whose ExpiresAt is the deadline of that lease. A request
        // running longer than the lease would otherwise lose its record mid-flight, which lets a concurrent
        // duplicate execute the operation and leaves the original unable to store its response.
        using var provider = Build();
        var now = _clock.GetUtcNow().UtcDateTime;
        await InsertAsync(
            provider,
            null,
            Record("in-progress-past-lease", now.AddMinutes(-1), status: 1),
            Record("completed-past-expiry", now.AddMinutes(-1), status: 2));

        Assert.Equal(1, await RunAsync(provider));
        Assert.Equal(["in-progress-past-lease"], await ReadAsync<AtriumIdempotencyRecord, string>(provider, null, static record => record.Id));
    }

    [Fact]
    public async Task Pass_IsSkippedWhileAnotherInstanceHoldsTheLease()
    {
        // Replicas of one deployment wake on the same schedule. Without a lease they scan and delete the
        // same rows at the same time, which is duplicated work at best and overlapping key-set deletes on
        // a server that deadlocks over them at worst.
        using var provider = Build();
        await InsertAsync(provider, null, Record("expired", _clock.GetUtcNow().UtcDateTime.AddMinutes(-1)));

        var permit = await AcquireAsync(provider, TimeSpan.FromMinutes(30));
        Assert.NotNull(permit);
        Assert.Equal(0, await RunAsync(provider));
        Assert.Equal(["expired"], await ReadAsync<AtriumIdempotencyRecord, string>(provider, null, static record => record.Id));

        await ReleaseAsync(provider, permit!);
        Assert.Equal(1, await RunAsync(provider));
    }

    [Fact]
    public async Task ExpiredLeaseIsTakeable_AndALateReleaseFreesNothing()
    {
        // A holder that was killed mid-pass never releases, so the window closing is what unblocks the
        // schedule. The dead holder's late release must not free the lease the live one is working under.
        using var provider = Build();
        var held = await AcquireAsync(provider, TimeSpan.FromMinutes(5));
        Assert.NotNull(held);

        _clock.Advance(TimeSpan.FromMinutes(6));
        var taken = await AcquireAsync(provider, TimeSpan.FromMinutes(5));
        Assert.NotNull(taken);
        Assert.NotEqual(held!.Owner, taken!.Owner);

        await ReleaseAsync(provider, held);
        Assert.Null(await AcquireAsync(provider, TimeSpan.FromMinutes(5)));

        await ReleaseAsync(provider, taken!);
        Assert.NotNull(await AcquireAsync(provider, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public async Task AFailingParticipantIsLoggedAndTheOthersStillRun()
    {
        // Registered before the module graph, so it runs first: the point is that what follows it still runs.
        using var provider = Build(before: services => services.AddSingleton<IAtriumRetentionParticipant, ThrowingParticipant>());
        await InsertAsync(provider, null, Record("expired", _clock.GetUtcNow().UtcDateTime.AddMinutes(-1)));

        Assert.Equal(1, await RunAsync(provider));
        Assert.Equal([], await ReadAsync<AtriumIdempotencyRecord, string>(provider, null, static record => record.Id));
    }

    [Fact]
    public async Task APassDeletesAtMostTheConfiguredBatches_AndTheNextPassTakesTheRest()
    {
        using var provider = Build(after: services => services.PostConfigure<AtriumRetentionOptions>(options =>
        {
            options.BatchSize = 2;
            options.MaxBatchesPerRun = 2;
        }));
        var expired = _clock.GetUtcNow().UtcDateTime.AddMinutes(-1);
        await InsertAsync(
            provider,
            null,
            Record("1", expired),
            Record("2", expired),
            Record("3", expired),
            Record("4", expired),
            Record("5", expired),
            Record("6", expired));

        Assert.Equal(4, await RunAsync(provider));

        // The second pass takes the two that are left and stops on the batch that comes back short.
        Assert.Equal(2, await RunAsync(provider));
        Assert.Equal(0, await RunAsync(provider));
    }

    [Fact]
    public async Task Pass_ReachesATenantThatKeepsItsOwnDatabase()
    {
        using var provider = Build(tenantDatabase: _database + ".tenant.db");
        using (var scope = provider.CreateScope())
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantThree))
        {
            await AtriumQuickSqlSchema.SyncStructureAsync(scope.ServiceProvider, TestContext.Current.CancellationToken);
        }

        var now = _clock.GetUtcNow().UtcDateTime;
        await InsertAsync(provider, null, Record("host-expired", now.AddMinutes(-1)));
        await InsertAsync(provider, TenantOne, Token(TenantOne.Id, "shared-dead", now.AddDays(-30)));
        await InsertAsync(
            provider,
            TenantThree,
            Token(TenantThree.Id, "own-dead", now.AddDays(-30)),
            Token(TenantThree.Id, "own-live", now.AddDays(5)));

        // One pass, two databases: the shared one first, then the tenant's own.
        Assert.Equal(3, await RunAsync(provider));
        Assert.Equal([], await ReadAsync<AtriumIdempotencyRecord, string>(provider, null, static record => record.Id));
        Assert.Equal([], await ReadAsync<AtriumRefreshToken, string>(provider, TenantOne, static token => token.TokenHash));
        Assert.Equal(["own-live"], await ReadAsync<AtriumRefreshToken, string>(provider, TenantThree, static token => token.TokenHash));
    }

    static async Task SeedAuditAsync(ServiceProvider provider, IReadOnlyList<AtriumAuditLogRecord> roots)
    {
        foreach (var root in roots)
        {
            var when = root.ExecutionTime;
            await InsertAsync(provider, TenantOne, root);
            await InsertAsync(
                provider,
                TenantOne,
                new AtriumAuditLogActionRecord { Id = root.Id + 10, TenantId = root.TenantId, AuditLogId = root.Id, MethodName = root.Action, ExecutionTime = when });
            await InsertAsync(
                provider,
                TenantOne,
                new AtriumAuditLogChangeRecord { Id = root.Id + 20, TenantId = root.TenantId, AuditLogId = root.Id, EntityType = "Doc", ChangeType = "Update" });
            await InsertAsync(
                provider,
                TenantOne,
                new AtriumAuditLogErrorRecord { Id = root.Id + 30, TenantId = root.TenantId, AuditLogId = root.Id, Ordinal = 1, Message = "boom" });
        }
    }

    static AtriumIdempotencyRecord Record(string id, DateTime expiresAt, int status = 2)
        => new()
        {
            Id = id,
            Fingerprint = new string('f', 64),
            LeaseId = "lease-" + id,
            Status = status,
            ExpiresAt = expiresAt,
            ResponseHeaders = "{}",
            CreatedAt = expiresAt.AddHours(-1),
        };

    AtriumRefreshToken Token(long? tenantId, string hash, DateTime expiresAt, DateTime? revokedAt = null)
        => new()
        {
            Id = Interlocked.Increment(ref _nextId),
            TenantId = tenantId,
            OwnerKey = tenantId is { } id ? "t:" + id.ToString(CultureInfo.InvariantCulture) : "host",
            UserId = 1,
            TokenHash = hash,
            FamilyId = "family-" + hash,
            SecurityStamp = "stamp",
            IssuedAt = expiresAt.AddDays(-30),
            ExpiresAt = expiresAt,
            RevokedAt = revokedAt,
            ConcurrencyStamp = "concurrency",
        };

    static async Task<AtriumRetentionPermit?> AcquireAsync(ServiceProvider provider, TimeSpan duration)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IAtriumRetentionGate>()
            .TryAcquireAsync(AtriumRetentionRunner.LeaseName, duration, TestContext.Current.CancellationToken);
    }

    static async Task ReleaseAsync(ServiceProvider provider, AtriumRetentionPermit permit)
    {
        using var scope = provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IAtriumRetentionGate>()
            .ReleaseAsync(permit, TestContext.Current.CancellationToken);
    }

    static async Task<int> RunAsync(ServiceProvider provider)
        => await provider.GetRequiredService<AtriumRetentionRunner>().RunAsync(TestContext.Current.CancellationToken);

    static async Task InsertAsync<T>(ServiceProvider provider, TenantInfo? tenant, params T[] rows) where T : class
    {
        using var scope = provider.CreateScope();
        using var change = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var orm = scope.ServiceProvider.GetRequiredService<QuickSqlOrm>();
        foreach (var row in rows)
        {
            await orm.Insert(row).ExecuteAffrowsAsync(TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Reads one column of every row, across tenants, in the database the tenant routes to.</summary>
    static async Task<TKey[]> ReadAsync<T, TKey>(
        ServiceProvider provider,
        TenantInfo? tenant,
        Expression<Func<T, TKey>> selector)
        where T : class
        where TKey : IComparable<TKey>
    {
        using var scope = provider.CreateScope();
        using var change = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var keys = await scope.ServiceProvider.GetRequiredService<IAtriumCrossTenantScope>().RunAsync(
            "retention-test-read",
            (session, token) => new ValueTask<List<TKey>>(session.Orm.Select<T>().Select(selector).ToListAsync(token)),
            TestContext.Current.CancellationToken).ConfigureAwait(false);
        keys.Sort();
        return [.. keys];
    }

    ServiceProvider Build(
        Action<ServiceCollection>? before = null,
        Action<ServiceCollection>? after = null,
        string? tenantDatabase = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(_clock);
        services.AddLogging();
        before?.Invoke(services);
        services.AddAtriumApplication<RetentionHostModule>();
        services.PostConfigure<Atrium.AuditLogging.AtriumAuditLoggingOptions>(options => options.ApplicationName = Application);
        services.AddSingleton<IPermissionDefinitionProvider, TestPermissionDefinitionProvider>();
        services.Configure<AtriumMultiTenancyOptions>(options =>
        {
            options.Tenants.Add(new TenantDefinition { Id = TenantOne.Id, Key = TenantOne.Key, Name = TenantOne.Name });
            options.Tenants.Add(new TenantDefinition { Id = TenantTwo.Id, Key = TenantTwo.Key, Name = TenantTwo.Name });
            if (tenantDatabase is not null)
            {
                options.Tenants.Add(new TenantDefinition
                {
                    Id = TenantThree.Id,
                    Key = TenantThree.Key,
                    Name = TenantThree.Name,
                    StorageMode = TenantStorageMode.DatabasePerTenant,
                    ConnectionStringName = TenantThree.ConnectionStringName,
                });
            }
        });
        if (tenantDatabase is not null)
        {
            services.Configure<AtriumQuickSqlOptions>(options =>
                options.TenantConnectionStrings[TenantThree.ConnectionStringName!] = $"Data Source={tenantDatabase}");
        }
        services.AddAtriumQuickSqlOrm(DbKind.Sqlite, $"Data Source={_database}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });
        after?.Invoke(services);

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        AtriumQuickSqlSchema.SyncStructureAsync(provider).GetAwaiter().GetResult();
        return provider;
    }

    sealed class ThrowingParticipant : IAtriumRetentionParticipant
    {
        public string Name => "broken";

        public ValueTask<int> PurgeAsync(
            IAtriumCrossTenantSession session,
            DateTime utcNow,
            int batchSize,
            CancellationToken cancellationToken)
            => throw new InvalidOperationException("simulated cleanup failure");
    }

    sealed class TestPermissionDefinitionProvider : IPermissionDefinitionProvider
    {
        public void Define(IPermissionDefinitionContext context)
        {
            context.GetOrAddGroup("Docs").AddPermission("Docs.Write", "Write documents");
        }
    }

    [DependsOn(
        typeof(AtriumIdentityModule),
        typeof(AtriumAuthorizationModule),
        typeof(AtriumMultiTenancyModule),
        typeof(AtriumIdempotencyQuickSqlModule),
        typeof(AtriumAuditLoggingModule))]
    sealed class RetentionHostModule : AtriumModule;
}
