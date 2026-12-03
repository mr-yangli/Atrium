using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Schema;
using Atrium.Data;
using Atrium.Modularity;
using Atrium.QuickSql;
using Xunit;

namespace Atrium.Core.Tests;

public sealed class AtriumDataSeedTests : IDisposable
{
    readonly string _database = Path.Combine(Path.GetTempPath(), $"atrium-seed-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_database))
        {
            File.Delete(_database);
        }
    }

    [Fact]
    public async Task Runner_RepeatsBaselineSeedsAndSkipsRecordedVersions()
    {
        var versions = new RecordingVersionStore();
        var baseline = new CountingContributor("baseline");
        var oneTime = new CountingContributor("fix-2026-12", "v1");
        var runner = new DataSeedRunner(versions);

        var first = await runner.RunAsync([baseline, oneTime], Context(), TestContext.Current.CancellationToken);
        var second = await runner.RunAsync([baseline, oneTime], Context(), TestContext.Current.CancellationToken);

        Assert.Equal(2, first);
        Assert.Equal(1, second);
        Assert.Equal(2, baseline.Runs);
        Assert.Equal(1, oneTime.Runs);
        var recorded = Assert.Single(versions.Recorded);
        Assert.Equal("fix-2026-12", recorded.Name);
        Assert.Equal("v1", recorded.Version);
    }

    [Fact]
    public async Task Runner_FailsOnDuplicateRegistrationAndBlankName()
    {
        var runner = new DataSeedRunner(new RecordingVersionStore());
        var contributors = new IDataSeedContributor[]
        {
            new CountingContributor("same", "v1"),
            new CountingContributor("same", "v1"),
        };

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.RunAsync(contributors, Context(), TestContext.Current.CancellationToken).AsTask());
        Assert.Contains("more than once", exception.Message, StringComparison.Ordinal);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            runner.RunAsync([new CountingContributor(" ")], Context(), TestContext.Current.CancellationToken).AsTask());
    }

    [Fact]
    public async Task Runner_DoesNotRecordWhenSeedFailsSoRetryRunsAgain()
    {
        var versions = new RecordingVersionStore();
        var failing = new ThrowingContributor();
        var runner = new DataSeedRunner(versions);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.RunAsync([failing], Context(), TestContext.Current.CancellationToken).AsTask());

        Assert.Empty(versions.Recorded);
        Assert.Equal(1, failing.Attempts);
    }

    [Fact]
    public async Task QuickSqlVersionStore_RecordsOnceAndSurvivesRounds()
    {
        using var provider = await BuildProviderAsync();
        int first;
        int second;

        using (var scope = provider.CreateScope())
        {
            var runner = scope.ServiceProvider.GetRequiredService<DataSeedRunner>();
            var contributors = scope.ServiceProvider.GetServices<IDataSeedContributor>().ToArray();
            first = await runner.RunAsync(contributors, Context(scope.ServiceProvider), TestContext.Current.CancellationToken);
            second = await runner.RunAsync(contributors, Context(scope.ServiceProvider), TestContext.Current.CancellationToken);
        }

        Assert.Equal(2, first);
        Assert.Equal(1, second);

        using var checkScope = provider.CreateScope();
        var orm = checkScope.ServiceProvider.GetRequiredService<QuickSqlOrm>();
        var record = Assert.Single(await orm.Select<AtriumDataSeedVersion>().ToListAsync());
        Assert.Equal("identity-fix", record.Name);
        Assert.Equal("2026-12-03", record.Version);
    }

    static DataSeedContext Context(IServiceProvider? services = null)
        => new(services ?? new ServiceCollection().BuildServiceProvider(), null);

    async Task<ServiceProvider> BuildProviderAsync()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddAtriumApplication<SeedHostModule>();
        services.AddSingleton<IDataSeedContributor, BaselineContributor>();
        services.AddSingleton<IDataSeedContributor, VersionedContributor>();
        services.AddScoped<IDataSeedVersionStore, AtriumQuickSqlDataSeedVersionStore>();
        services.AddSingleton<IQuickSqlSchemaContributor, DataSeedVersionSchemaContributor>();
        services.AddAtriumQuickSqlOrm(DbKind.Sqlite, $"Data Source={_database}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await AtriumQuickSqlSchema.SyncStructureAsync(provider);
        return provider;
    }

    [DependsOn(typeof(AtriumQuickSqlModule), typeof(AtriumDataSeedModule))]
    sealed class SeedHostModule : AtriumModule;

    sealed class BaselineContributor : IDataSeedContributor
    {
        public string Name => "baseline";

        public string? Version => null;

        public ValueTask SeedAsync(DataSeedContext context, CancellationToken cancellationToken)
            => ValueTask.CompletedTask;
    }

    sealed class VersionedContributor : IDataSeedContributor
    {
        public string Name => "identity-fix";

        public string? Version => "2026-12-03";

        public ValueTask SeedAsync(DataSeedContext context, CancellationToken cancellationToken)
            => ValueTask.CompletedTask;
    }

    sealed class CountingContributor(string name, string? version = null) : IDataSeedContributor
    {
        public string Name { get; } = name;

        public string? Version { get; } = version;

        public int Runs { get; private set; }

        public ValueTask SeedAsync(DataSeedContext context, CancellationToken cancellationToken)
        {
            Runs++;
            return ValueTask.CompletedTask;
        }
    }

    sealed class ThrowingContributor : IDataSeedContributor
    {
        public string Name => "broken";

        public string? Version => "v1";

        public int Attempts { get; private set; }

        public ValueTask SeedAsync(DataSeedContext context, CancellationToken cancellationToken)
        {
            Attempts++;
            throw new InvalidOperationException("seed failed");
        }
    }

    sealed class RecordingVersionStore : IDataSeedVersionStore
    {
        readonly List<(string Name, string Version)> _recorded = [];

        public IReadOnlyList<(string Name, string Version)> Recorded => _recorded;

        public ValueTask<bool> HasExecutedAsync(
            string name,
            string version,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(_recorded.Any(existing => existing.Name == name && existing.Version == version));

        public ValueTask RecordAsync(string name, string version, CancellationToken cancellationToken)
        {
            _recorded.Add((name, version));
            return ValueTask.CompletedTask;
        }
    }
}
