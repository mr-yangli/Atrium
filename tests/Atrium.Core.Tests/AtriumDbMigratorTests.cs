using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Schema;
using Atrium.Data;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.QuickSql;
using Atrium.Uow;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Covers the migration entry point, whose whole purpose is being run twice: once successfully, and once after
/// an interrupted run left a version row missing.
/// </summary>
public sealed class AtriumDbMigratorTests : IDisposable
{
    static readonly List<string> Calls = [];
    readonly string _database = Path.Combine(Path.GetTempPath(), $"atrium-migrate-{Guid.NewGuid():N}.db");

    /// <summary>Contributors record here, so the assertions can see calls made from inside the container.</summary>
    internal static void Record(string name) => Calls.Add(name);

    /// <summary>Tenant the contributor actually saw, captured inside its own scope.</summary>
    internal static readonly List<long?> TenantsSeen = [];

    /// <summary>Makes the second contributor fail once, to prove an interrupted run resumes rather than repeats.</summary>
    internal static bool ShouldFailSecond { get; set; }

    public AtriumDbMigratorTests() => Calls.Clear();

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_database))
        {
            File.Delete(_database);
        }
    }

    [Fact]
    public async Task VersionedSeedsRunOnceAndBaselinesRunEveryTime()
    {
        using var provider = BuildProvider();

        var first = await AtriumDbMigrator.RunAsync(provider, cancellationToken: TestContext.Current.CancellationToken);
        var second = await AtriumDbMigrator.RunAsync(provider, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(first.SchemaSynced);
        Assert.Equal(["baseline:baseline", "migrator-first:1", "migrator-second:1"], first.Executed);
        Assert.Equal(["baseline:baseline"], second.Executed);
        Assert.Equal(2, second.Skipped);
        Assert.Equal(2, Calls.Count(static name => name == "baseline"));
        Assert.Equal(1, Calls.Count(static name => name == "migrator-first"));
    }

    [Fact]
    public async Task InterruptedRunLeavesNoVersionRowAndResumesAtTheSameContributor()
    {
        using var provider = BuildProvider();
        ShouldFailSecond = true;

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AtriumDbMigrator.RunAsync(provider, cancellationToken: TestContext.Current.CancellationToken).AsTask());
        Assert.Contains("migrator-second", exception.Message, StringComparison.Ordinal);
        Assert.Contains("resumes here", exception.Message, StringComparison.Ordinal);

        // The completed contributor kept its record; the failed one left neither its data nor its version row.
        await using (var check = provider.CreateAsyncScope())
        {
            var rows = await check.ServiceProvider.GetRequiredService<QuickSqlOrm>()
                .Select<AtriumDataSeedVersion>().ToListAsync();
            Assert.Equal(["migrator-first"], rows.Select(static row => row.Name).ToArray());
            Assert.Equal(1, Calls.Count(static name => name == "migrator-second"));
        }

        ShouldFailSecond = false;
        var resumed = await AtriumDbMigrator.RunAsync(provider, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(["baseline:baseline", "migrator-second:1"], resumed.Executed);
        Assert.Equal(1, resumed.Skipped);
        await using var scope = provider.CreateAsyncScope();
        var records = await scope.ServiceProvider.GetRequiredService<QuickSqlOrm>()
            .Select<AtriumDataSeedVersion>().ToListAsync();
        Assert.Equal(2, records.Count);
    }

    [Fact]
    public async Task EachTenantTargetSeedsEveryContributorOnce()
    {
        using var provider = BuildProvider();
        var options = new AtriumMigrationOptions { TenantTargets = [null, 1, 2] };

        TenantsSeen.Clear();
        var report = await AtriumDbMigrator.RunAsync(provider, options, TestContext.Current.CancellationToken);
        Assert.Equal([null, 1L, 2L], TenantsSeen);

        // Versioned records carry the tenant, so every target runs every contributor once: a tenant
        // onboarded after a versioned seed must still receive it, which a host-only record would report as
        // already done.
        Assert.Equal(9, report.Executed.Count);
        Assert.Equal(0, report.Skipped);
        Assert.Equal(3, report.Executed.Count(static key => key == "migrator-first:1"));
        Assert.Equal(3, Calls.Count(static name => name == "baseline"));
    }

    [Fact]
    public async Task UnregisteredTenantTargetIsRefusedRatherThanSeedingTheHost()
    {
        using var provider = BuildProvider();

        // Routing is decided from the tenant record the store hands back. Guessing it from a bare id
        // defaulted the tenant to the shared database, which seeded a dedicated-database tenant into the
        // host and still reported success.
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AtriumDbMigrator.RunAsync(
                provider,
                new AtriumMigrationOptions { TenantTargets = [99] },
                TestContext.Current.CancellationToken).AsTask());

        Assert.Contains("99", exception.Message, StringComparison.Ordinal);
        Assert.Contains("not registered", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SchemaOnlyAndSeedOnlyRunsAreBothSupported()
    {
        using var provider = BuildProvider();
        Calls.Clear();

        var schemaOnly = await AtriumDbMigrator.RunAsync(
            provider,
            new AtriumMigrationOptions { SeedData = false },
            TestContext.Current.CancellationToken);
        Assert.True(schemaOnly.SchemaSynced);
        Assert.Empty(schemaOnly.Executed);
        Assert.Empty(Calls);

        var seedOnly = await AtriumDbMigrator.RunAsync(
            provider,
            new AtriumMigrationOptions { SyncSchema = false },
            TestContext.Current.CancellationToken);
        Assert.False(seedOnly.SchemaSynced);
        Assert.Equal(3, seedOnly.Executed.Count);
    }


    ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddLogging();
        services.Configure<AtriumMultiTenancyOptions>(options =>
        {
            options.Tenants.Add(new TenantDefinition { Id = 1, Key = "one", Name = "One" });
            options.Tenants.Add(new TenantDefinition { Id = 2, Key = "two", Name = "Two" });
        });
        // Contributors and the version store arrive through the convention scan, the way a host would get them.
        services.AddAtriumApplication<MigratorHostModule>();
        // Registered here rather than discovered: public top-level contributors would join every other
        // fixture in this assembly, and two contributors named baseline are a real duplicate.
        services.AddScoped<IDataSeedContributor, BaselineSeedContributor>();
        services.AddScoped<IDataSeedContributor, FirstVersionedSeedContributor>();
        services.AddScoped<IDataSeedContributor, SecondVersionedSeedContributor>();
        services.AddAtriumQuickSqlOrm(DbKind.Sqlite, $"Data Source={_database}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        AtriumQuickSqlSchema.SyncStructureAsync(provider).GetAwaiter().GetResult();
        return provider;
    }

    [DependsOn(
        typeof(AtriumQuickSqlModule),
        typeof(AtriumDataSeedModule),
        typeof(AtriumUowModule),
        typeof(AtriumMultiTenancyModule))]
    sealed class MigratorHostModule : AtriumModule;

    sealed class BaselineSeedContributor : IDataSeedContributor
    {
        public string Name => "baseline";

        public string? Version => null;

        public ValueTask SeedAsync(DataSeedContext context, CancellationToken cancellationToken)
        {
            Record("baseline");
            // The point of the record is the ordering inside AtriumDbMigrator: the ambient tenant must be
            // set before the scope resolves its ORM, or DatabasePerTenant seeds into the wrong database.
            // Per-tenant connection strings are not exercised here; only the context the contributor sees is.
            lock (TenantsSeen)
            {
                TenantsSeen.Add(context.Services.GetRequiredService<Atrium.MultiTenancy.ICurrentTenant>().Id);
            }

            return ValueTask.CompletedTask;
        }
    }

    sealed class FirstVersionedSeedContributor : IDataSeedContributor
    {
        public string Name => "migrator-first";

        public string? Version => "1";

        public ValueTask SeedAsync(DataSeedContext context, CancellationToken cancellationToken)
        {
            Record("migrator-first");
            return ValueTask.CompletedTask;
        }
    }

    sealed class SecondVersionedSeedContributor : IDataSeedContributor
    {
        public string Name => "migrator-second";

        public string? Version => "1";

        public ValueTask SeedAsync(DataSeedContext context, CancellationToken cancellationToken)
        {
            Record("migrator-second");
            if (ShouldFailSecond)
            {
                throw new InvalidOperationException("simulated interruption");
            }

            return ValueTask.CompletedTask;
        }
    }
}

