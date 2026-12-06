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
/// migration runner (multi-statement scripts, the run record, the checksum guard), index creation behind the
/// retention predicates, and the tracked repository path with its tenant filter.
/// </summary>
/// <remarks>
/// Every fact skips when its target is not configured on the machine, so the offline gate stays green; a
/// passing run here means the target was really reached, not that the assertion was skipped.
/// </remarks>
public sealed class AtriumLiveDbTests
{
    /// <summary>The providers this book knows how to reach, when the live switch is on.</summary>
    public static TheoryData<DbKind> ConfiguredTargets { get; } = new(
        DbKind.PostgreSql, DbKind.MySql, DbKind.Xugu, DbKind.OceanBase);

    /// <summary>
    /// Live facts are opt-in with <c>ATRIUM_LIVE_DB=1</c>. The offline gate stays green on a machine with no
    /// servers, and a provider defect gets triaged on purpose instead of showing up as a red run nobody asked
    /// for. With the switch on, an unreachable target still skips with the server's own reason, so a run says
    /// what it actually covered.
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
        await LiveDbTargets.EnsureDatabaseAsync(kind);

        // Two versions plus a deliberately multi-statement script: a script that both changes the shape and
        // backfills it is the ordinary case, and whether one command may carry two statements is exactly the
        // kind of thing that differs between drivers.
        var history = new ScriptHistory(
            ("0001", "create", "CREATE TABLE AtriumLiveDoc (Id BIGINT NOT NULL, Title VARCHAR(64) NULL)"),
            ("0002", "seed", "INSERT INTO AtriumLiveDoc (Id, Title) VALUES (1, 'first'); INSERT INTO AtriumLiveDoc (Id, Title) VALUES (2, 'second')"));

        using var first = await BuildAsync(kind, history);
        await ResetAsync(kind, first);

        var report = await AtriumDbMigrator.RunAsync(first, new AtriumMigrationOptions { SeedData = false }, TestContext.Current.CancellationToken);
        Assert.Equal(["live:0001", "live:0002"], report.SqlMigrations);

        using (var verify = first.CreateScope())
        {
            Assert.Equal(2, await CountAsync(verify.ServiceProvider, "AtriumLiveDoc"));
        }

        // A second run must be a no-op: this is what makes a rerun of the migrator safe in production.
        var again = await AtriumDbMigrator.RunAsync(first, new AtriumMigrationOptions { SeedData = false }, TestContext.Current.CancellationToken);
        Assert.Equal([], again.SqlMigrations);
    }

    [Theory]
    [MemberData(nameof(ConfiguredTargets))]
    public async Task EditedScriptIsRefusedOnEveryTarget(DbKind kind)
    {
        RequireLiveSwitch();
        await LiveDbTargets.SkipUnlessAvailableAsync(kind);
        await LiveDbTargets.EnsureDatabaseAsync(kind);

        var history = new ScriptHistory(("0001", "create", "CREATE TABLE AtriumLiveDoc (Id BIGINT NOT NULL, Title VARCHAR(64) NULL)"));
        using var provider = await BuildAsync(kind, history);
        await ResetAsync(kind, provider);
        await AtriumDbMigrator.RunAsync(provider, new AtriumMigrationOptions { SeedData = false }, TestContext.Current.CancellationToken);

        history.Replace("0001", "CREATE TABLE AtriumLiveDoc (Id BIGINT NOT NULL, Title VARCHAR(128) NULL)");
        var failure = await Assert.ThrowsAsync<AtriumSqlMigrationException>(
            async () => await AtriumDbMigrator.RunAsync(provider, new AtriumMigrationOptions { SeedData = false }, TestContext.Current.CancellationToken));
        Assert.Contains("live:0001", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(ConfiguredTargets))]
    public async Task RetentionDeletesOnlyWhatItsPredicatesAllow(DbKind kind)
    {
        RequireLiveSwitch();
        await LiveDbTargets.SkipUnlessAvailableAsync(kind);
        await LiveDbTargets.EnsureDatabaseAsync(kind);

        using var provider = await BuildAsync(kind, new ScriptHistory());
        await ResetAsync(kind, provider);
        var now = DateTime.UtcNow.AddMinutes(-5);

        // Both rows are past expiry, but only the completed one is garbage: the in-progress row holds a live
        // lease. The distinction survives or fails per provider, since the predicate lands on real SQL.
        await InsertAsync(provider, new AtriumIdempotencyRecord
        {
            Id = "live-completed",
            Fingerprint = new string('f', 64),
            LeaseId = "lease-1",
            Status = 2,
            ExpiresAt = now,
            CreatedAt = now.AddHours(-1),
            ResponseHeaders = "{}",
        });
        await InsertAsync(provider, new AtriumIdempotencyRecord
        {
            Id = "live-in-progress",
            Fingerprint = new string('g', 64),
            LeaseId = "lease-2",
            Status = 1,
            ExpiresAt = now,
            CreatedAt = now.AddHours(-1),
            ResponseHeaders = "{}",
        });

        using var scope = provider.CreateScope();
        var removed = await scope.ServiceProvider.GetRequiredService<AtriumRetentionRunner>()
            .RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, removed);
        Assert.Equal(1, await CountAsync(scope.ServiceProvider, "AtriumIdempotency"));
    }

    [Theory]
    [MemberData(nameof(ConfiguredTargets))]
    public async Task RepositoryWritesStayOnTheTrackedPath(DbKind kind)
    {
        RequireLiveSwitch();
        await LiveDbTargets.SkipUnlessAvailableAsync(kind);
        await LiveDbTargets.EnsureDatabaseAsync(kind);

        using var provider = await BuildAsync(kind, new ScriptHistory());
        await ResetAsync(kind, provider);

        long id;
        using (var scope = provider.CreateScope())
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(new TenantInfo(7, "live-tenant", "Live")))
        {
            var repository = scope.ServiceProvider.GetRequiredService<IRepository<RepoDoc, long>>();
            var doc = new RepoDoc { Id = 900_001, Title = "live" };
            await repository.InsertAsync(doc, autoSave: true, TestContext.Current.CancellationToken);
            id = doc.Id;

            doc.Title = "live-renamed";
            await repository.UpdateAsync(doc, autoSave: true, TestContext.Current.CancellationToken);
            Assert.Equal("live-renamed", (await repository.GetAsync(id, TestContext.Current.CancellationToken)).Title);
        }

        // Another tenant must not see it: the mandatory filter is enforced by the session the repository
        // writes through, which is the reason repositories exist here rather than raw statements.
        using (var other = provider.CreateScope())
        using (other.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(new TenantInfo(8, "other", "Other")))
        {
            var repository = other.ServiceProvider.GetRequiredService<IRepository<RepoDoc, long>>();
            Assert.Null(await repository.FindAsync(id, TestContext.Current.CancellationToken));
        }

        using (var cleanup = provider.CreateScope())
        using (cleanup.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(new TenantInfo(7, "live-tenant", "Live")))
        {
            await cleanup.ServiceProvider.GetRequiredService<IRepository<RepoDoc, long>>()
                .DeleteAsync(id, autoSave: true, TestContext.Current.CancellationToken);
        }
    }


    static async Task ResetAsync(DbKind kind, ServiceProvider provider)
    {
        // A live run must be repeatable: the migration and retention facts describe a first run, so whatever
        // an earlier run left has to go first.
        //
        // The framework's own tables are cleared through the ORM rather than by raw SQL text: PostgreSQL
        // folds an unquoted identifier to lower case, so a hand-written DELETE would name a relation that
        // does not exist, get swallowed as "already clean", and leave the previous run's rows behind — which
        // then reads as a duplicate key on insert, or as an empty migration history on a rerun.
        using (var scope = provider.CreateScope())
        {
            var orm = scope.ServiceProvider.GetRequiredService<QuickSqlOrm>();
            await orm.Delete<AtriumSqlMigrationRun>()
                .Where(row => row.Contributor == "live").ExecuteAffrowsAsync(TestContext.Current.CancellationToken);
            await orm.Delete<AtriumIdempotencyRecord>()
                .Where(row => row.Id.StartsWith("live-", StringComparison.Ordinal))
                .ExecuteAffrowsAsync(TestContext.Current.CancellationToken);
            await orm.Delete<RepoDoc>().Where(row => row.Title.StartsWith("live", StringComparison.Ordinal))
                .ExecuteAffrowsAsync(TestContext.Current.CancellationToken);
        }

        // The script's own table is a test artefact, so it is dropped; the quoting follows the server, since
        // only some of them fold case.
        var table = kind == DbKind.PostgreSql ? "\"AtriumLiveDoc\"" : "AtriumLiveDoc";
        using (var scope = provider.CreateScope())
        {
            try
            {
                await scope.ServiceProvider.GetRequiredService<QuickSqlOrm>()
                    .Ado.ExecuteNonQueryAsync($"DROP TABLE IF EXISTS {table}");
            }
            catch (Exception exception) when (exception.Message.Contains("does not exist", StringComparison.OrdinalIgnoreCase)
                || exception.Message.Contains("doesn't exist", StringComparison.OrdinalIgnoreCase)
                || exception.Message.Contains("Unknown table", StringComparison.OrdinalIgnoreCase))
            {
            }
        }
    }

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

        // Structure sync is an explicit step in this framework, because a request path must never alter a
        // production schema. A live host therefore has to run it before its tables exist, exactly as the
        // SQLite hosts in this book do.
        await AtriumQuickSqlSchema.SyncStructureAsync(provider, TestContext.Current.CancellationToken);
        return provider;
    }

    static async Task<int> CountAsync(IServiceProvider provider, string table)
    {
        using var scope = provider.CreateScope();
        var rows = await scope.ServiceProvider.GetRequiredService<QuickSqlOrm>()
            .Ado.QueryAsync<int>($"SELECT COUNT(*) AS Value FROM {table}");
        return rows.Count;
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
    typeof(Atrium.Idempotency.QuickSql.AtriumIdempotencyQuickSqlModule))]
sealed class LiveDbHostModule : AtriumModule;
