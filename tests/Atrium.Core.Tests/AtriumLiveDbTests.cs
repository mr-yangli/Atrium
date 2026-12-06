using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Schema;
using Atrium.Idempotency.QuickSql;
using Atrium.Data;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.QuickSql;
using Atrium.Security;
using Atrium.Uow;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Runs the provider-sensitive parts of Atrium against real servers instead of only SQLite: the SQL
/// migration runner, index creation behind the retention predicates, and the tracked repository path with
/// its tenant filter.
/// </summary>
/// <remarks>
/// <para>
/// Every fact skips unless <c>ATRIUM_LIVE_DB=1</c> and the target answers, so the offline gate stays green
/// and a run says what it actually covered. Counting and cleanup go through the ORM rather than hand-written
/// SQL: an unquoted identifier in raw text is folded to lower case by PostgreSQL, which made the harness
/// report a missing table that the framework had in fact created.
/// </para>
/// </remarks>
public sealed class AtriumLiveDbTests
{
    // A per-run table name, all lower case, so no server's identifier folding can make the create and the
    // drop disagree, and a previous run's leftover cannot collide with this one.
    readonly string _probeTable = "atrium_live_doc_" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>The providers this book knows how to reach, when the live switch is on.</summary>
    public static TheoryData<DbKind> ConfiguredTargets { get; } = new(
        DbKind.PostgreSql, DbKind.MySql, DbKind.Xugu, DbKind.OceanBase);

    /// <summary>
    /// Live facts are opt-in. The offline gate stays green on a machine with no servers, and a provider
    /// defect gets triaged on purpose instead of showing up as a red run nobody asked for.
    /// </summary>
    static void RequireLiveSwitch()
    {
        if (Environment.GetEnvironmentVariable("ATRIUM_LIVE_DB") != "1")
        {
            Assert.Skip("跨 Provider 活靶默认关：设 ATRIUM_LIVE_DB=1 开启（见 docs/testing.md）。");
        }
    }

    [Theory]
    [MemberData(nameof(ConfiguredTargets))]
    public async Task MigrationScripts_ApplyInOrderRecordAndRefuseToRerun(DbKind kind)
    {
        RequireLiveSwitch();
        await LiveDbTargets.SkipUnlessAvailableAsync(kind);

        // Two versions, the second one deliberately two statements: a script that changes the shape and
        // backfills it is the ordinary case, and some servers run only the first statement of a batched
        // command — which is why the runner splits (AtriumSqlScript).
        var history = new ScriptHistory(
            ("0001", "create", $"CREATE TABLE {_probeTable} (Id BIGINT NOT NULL, Title VARCHAR(64) NULL)"),
            ("0002", "seed", $"INSERT INTO {_probeTable} (Id, Title) VALUES (1, 'first'); INSERT INTO {_probeTable} (Id, Title) VALUES (2, 'second')"));

        using var provider = await BuildAsync(kind, history);
        await ResetAsync(provider);

        var report = await AtriumDbMigrator.RunAsync(provider, new AtriumMigrationOptions { SeedData = false }, TestContext.Current.CancellationToken);
        Assert.Equal(["live:0001", "live:0002"], report.SqlMigrations);

        using (var verify = provider.CreateScope())
        {
            Assert.Equal(2, await MigrationCountAsync(verify.ServiceProvider));
            Assert.Equal(2, await ProbeCountAsync(verify.ServiceProvider, _probeTable));
        }

        // A rerun must be a no-op: this is what makes re-running the migrator safe during a rollout.
        var again = await AtriumDbMigrator.RunAsync(provider, new AtriumMigrationOptions { SeedData = false }, TestContext.Current.CancellationToken);
        Assert.Equal([], again.SqlMigrations);

        await DropProbeTableAsync(provider, kind);
    }

    [Theory]
    [MemberData(nameof(ConfiguredTargets))]
    public async Task EditedScriptIsRefusedOnEveryTarget(DbKind kind)
    {
        RequireLiveSwitch();
        await LiveDbTargets.SkipUnlessAvailableAsync(kind);

        var history = new ScriptHistory(("0001", "create", $"CREATE TABLE {_probeTable} (Id BIGINT NOT NULL, Title VARCHAR(64) NULL)"));
        using var provider = await BuildAsync(kind, history);
        await ResetAsync(provider);
        await AtriumDbMigrator.RunAsync(provider, new AtriumMigrationOptions { SeedData = false }, TestContext.Current.CancellationToken);

        // The usual accident: someone amended a released script instead of adding a new one.
        history.Replace("0001", $"CREATE TABLE {_probeTable} (Id BIGINT NOT NULL, Title VARCHAR(128) NULL)");
        var failure = await Assert.ThrowsAsync<AtriumSqlMigrationException>(
            async () => await AtriumDbMigrator.RunAsync(provider, new AtriumMigrationOptions { SeedData = false }, TestContext.Current.CancellationToken));
        Assert.Contains("live:0001", failure.Message, StringComparison.Ordinal);

        await DropProbeTableAsync(provider, kind);
    }

    [Theory]
    [MemberData(nameof(ConfiguredTargets))]
    public async Task RetentionDeletesOnlyWhatItsPredicatesAllow(DbKind kind)
    {
        RequireLiveSwitch();
        await LiveDbTargets.SkipUnlessAvailableAsync(kind);

        using var provider = await BuildAsync(kind, new ScriptHistory());
        await ResetAsync(provider);
        var now = DateTime.UtcNow.AddMinutes(-5);

        // Both rows are past expiry, but only the completed one is garbage: the in-progress row holds a live
        // lease. Whether that distinction survives depends on real SQL, so it is checked per provider.
        await InsertAsync(provider, IdempotencyRow("live-completed", 2, now));
        await InsertAsync(provider, IdempotencyRow("live-in-progress", 1, now));

        using var scope = provider.CreateScope();
        var removed = await scope.ServiceProvider.GetRequiredService<AtriumRetentionRunner>()
            .RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, removed);
        Assert.Equal(1, await IdempotencyCountAsync(scope.ServiceProvider));
    }

    [Theory]
    [MemberData(nameof(ConfiguredTargets))]
    public async Task RepositoryWritesStayOnTheTrackedPath(DbKind kind)
    {
        RequireLiveSwitch();
        await LiveDbTargets.SkipUnlessAvailableAsync(kind);

        using var provider = await BuildAsync(kind, new ScriptHistory());
        await ResetAsync(provider);

        long id;
        using (var scope = provider.CreateScope())
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(new TenantInfo(7, "live-tenant", "Live")))
        {
            var repository = scope.ServiceProvider.GetRequiredService<IRepository<RepoDoc, long>>();
            var doc = new RepoDoc { Id = 900_001, Title = "live-created" };
            await repository.InsertAsync(doc, autoSave: true, TestContext.Current.CancellationToken);
            id = doc.Id;

            doc.Title = "live-renamed";
            await repository.UpdateAsync(doc, autoSave: true, TestContext.Current.CancellationToken);
            Assert.Equal("live-renamed", (await repository.GetAsync(id, TestContext.Current.CancellationToken)).Title);
        }

        // Another tenant must not see it: the mandatory filter is enforced by the session the repository
        // writes through, which is why repositories exist here rather than raw statements.
        using (var other = provider.CreateScope())
        using (other.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(new TenantInfo(8, "other", "Other")))
        {
            Assert.Null(await other.ServiceProvider.GetRequiredService<IRepository<RepoDoc, long>>()
                .FindAsync(id, TestContext.Current.CancellationToken));
        }

        using (var cleanup = provider.CreateScope())
        using (cleanup.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(new TenantInfo(7, "live-tenant", "Live")))
        {
            var repository = cleanup.ServiceProvider.GetRequiredService<IRepository<RepoDoc, long>>();
            await repository.DeleteAsync(id, autoSave: true, TestContext.Current.CancellationToken);
            Assert.Null(await repository.FindAsync(id, TestContext.Current.CancellationToken));
        }
    }

    static AtriumIdempotencyRecord IdempotencyRow(string id, int status, DateTime expiresAt)
        => new()
        {
            Id = id,
            Fingerprint = new string('f', 64),
            LeaseId = "lease-" + id,
            Status = status,
            ExpiresAt = expiresAt,
            CreatedAt = expiresAt.AddHours(-1),
            ResponseHeaders = "{}",
        };

    static async Task<ServiceProvider> BuildAsync(DbKind kind, IAtriumSqlMigrationContributor history)
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddLogging();
        services.AddAtriumApplication<LiveDbHostModule>();
        services.AddSingleton(history);
        services.AddAtriumQuickSqlOrm(kind, LiveDbTargets.Connection(kind)!, builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // Structure sync is an explicit step here, because a request path must never alter a production
        // schema; a live host has to run it before its tables exist, as the SQLite hosts do.
        await AtriumQuickSqlSchema.SyncStructureAsync(provider, TestContext.Current.CancellationToken);
        return provider;
    }

    static async Task ResetAsync(ServiceProvider provider)
    {
        // Rows, not tables: the framework reads its own history table, and a dropped one would read back as
        // an empty history, making a rerun look like a first run.
        using var scope = provider.CreateScope();
        var orm = scope.ServiceProvider.GetRequiredService<QuickSqlOrm>();
        await orm.Delete<AtriumSqlMigrationRun>()
            .Where(row => row.Contributor == "live").ExecuteAffrowsAsync(TestContext.Current.CancellationToken);
        await orm.Delete<AtriumIdempotencyRecord>()
            .Where(row => row.Id.StartsWith("live-", StringComparison.Ordinal))
            .ExecuteAffrowsAsync(TestContext.Current.CancellationToken);
        await orm.Delete<RepoDoc>()
            .Where(row => row.Title.StartsWith("live-", StringComparison.Ordinal))
            .ExecuteAffrowsAsync(TestContext.Current.CancellationToken);
    }

    async Task DropProbeTableAsync(ServiceProvider provider, DbKind kind)
    {
        using var scope = provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<QuickSqlOrm>()
            .Ado.ExecuteNonQueryAsync($"DROP TABLE IF EXISTS {_probeTable}");
    }

    static async Task<int> MigrationCountAsync(IServiceProvider provider)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<QuickSqlOrm>()
            .Select<AtriumSqlMigrationRun>()
            .Where(row => row.Contributor == "live")
            .CountAsync(TestContext.Current.CancellationToken);
    }

    static async Task<int> IdempotencyCountAsync(IServiceProvider provider)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<QuickSqlOrm>()
            .Select<AtriumIdempotencyRecord>().CountAsync(TestContext.Current.CancellationToken);
    }

    static async Task<int> ProbeCountAsync(IServiceProvider provider, string table)
    {
        using var scope = provider.CreateScope();
        var rows = await scope.ServiceProvider.GetRequiredService<QuickSqlOrm>()
            .Ado.QueryAsync<int>($"SELECT COUNT(*) AS Value FROM {table}");
        // The scalar is the value inside the single returned row; counting the rows would always answer 1.
        return rows.First();
    }

    static async Task InsertAsync(ServiceProvider provider, AtriumIdempotencyRecord record)
    {
        using var scope = provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<QuickSqlOrm>()
            .Insert(record).ExecuteAffrowsAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>A script history the test controls, so versions and edited text are exact.</summary>
    sealed class ScriptHistory(params (string Version, string Name, string Sql)[] scripts) : IAtriumSqlMigrationContributor
    {
        readonly List<AtriumSqlMigration> migrations = [.. scripts.Select(script =>
            new AtriumSqlMigration(script.Version, script.Name, script.Sql, AtriumSqlMigration.ComputeChecksum(script.Sql)))];

        public string Name => "live";

        public IReadOnlyList<AtriumSqlMigration> GetMigrations() => [.. migrations];

        public void Replace(string version, string sql)
        {
            var index = migrations.FindIndex(migration => migration.Version == version);
            migrations[index] = migrations[index] with { Sql = sql, Checksum = AtriumSqlMigration.ComputeChecksum(sql) };
        }
    }
}

[DependsOn(
    typeof(AtriumQuickSqlModule),
    typeof(AtriumMultiTenancyModule),
    typeof(AtriumDataModule),
    typeof(AtriumSecurityModule),
    typeof(AtriumIdempotencyQuickSqlModule))]
sealed class LiveDbHostModule : AtriumModule;
