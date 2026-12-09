using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Schema;
using Motte.Modularity;
using Motte.MultiTenancy;
using Motte.QuickSql;
using Motte.Security;
using Xunit;

namespace Motte.Core.Tests;

/// <summary>
/// Runs the versioned SQL history against a live SQLite database: order, the run record, the checksum guard,
/// and what an interrupted script leaves behind are exactly the things a deployment discovers at the worst
/// moment if they are wrong.
/// </summary>
public sealed class MotteSqlMigrationTests : IDisposable
{
    readonly string _database = Path.Combine(Path.GetTempPath(), $"motte-sqlmig-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_database))
        {
            File.Delete(_database);
        }
    }

    [Fact]
    public async Task FirstRun_AppliesPendingScriptsInVersionOrder()
    {
        using var provider = Build(out var history);
        history.Add("0001", "create widgets", "CREATE TABLE Widgets (Id INTEGER PRIMARY KEY, Name TEXT);");
        history.Add("0002", "add index", "CREATE INDEX IX_Widgets_Name ON Widgets (Name);");

        var report = await MotteDbMigrator.RunAsync(provider, null, TestContext.Current.CancellationToken);
        Assert.Equal(["orders:0001", "orders:0002"], report.SqlMigrations);
        Assert.True(await TableExistsAsync(provider, "Widgets"));
        Assert.Equal(2, await CountAsync(provider, "MotteSqlMigration"));
    }

    [Fact]
    public async Task Rerun_AppliesNothingAndRecordsNothingTwice()
    {
        using var provider = Build(out var history);
        history.Add("0001", "create widgets", "CREATE TABLE Widgets (Id INTEGER PRIMARY KEY);");
        await MotteDbMigrator.RunAsync(provider, null, TestContext.Current.CancellationToken);

        var second = await MotteDbMigrator.RunAsync(provider, null, TestContext.Current.CancellationToken);

        Assert.Equal([], second.SqlMigrations);
        Assert.Equal(1, await CountAsync(provider, "MotteSqlMigration"));
    }

    [Fact]
    public async Task VersionsSortNumericallySoTenFollowsTwo()
    {
        using var provider = Build(out var history);
        history.Add("2", "second", "CREATE TABLE T2 (Id INTEGER PRIMARY KEY);");
        history.Add("10", "tenth", "CREATE TABLE T10 (Id INTEGER PRIMARY KEY);");
        history.Add("1", "first", "CREATE TABLE T1 (Id INTEGER PRIMARY KEY);");

        var report = await MotteDbMigrator.RunAsync(provider, null, TestContext.Current.CancellationToken);

        // Ordinal sorting would put 10 before 2 and run the schema out of the order the author meant.
        Assert.Equal(["orders:1", "orders:2", "orders:10"], report.SqlMigrations);
    }

    [Fact]
    public async Task EditedScript_ThatAlreadyRanIsRefused()
    {
        using var provider = Build(out var history);
        history.Add("0001", "create widgets", "CREATE TABLE Widgets (Id INTEGER PRIMARY KEY);");
        await MotteDbMigrator.RunAsync(provider, null, TestContext.Current.CancellationToken);

        // The usual accident: someone amended a released script instead of adding a new one.
        history.Replace("0001", "CREATE TABLE Widgets (Id INTEGER PRIMARY KEY, Extra TEXT);");

        var failure = await Assert.ThrowsAsync<MotteSqlMigrationException>(
            async () => await MotteDbMigrator.RunAsync(provider, null, TestContext.Current.CancellationToken));
        Assert.Contains("orders:0001", failure.Message, StringComparison.Ordinal);
        Assert.Contains("changed after it was applied", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailedScript_LeavesNeitherHalfBehind()
    {
        using var provider = Build(out var history);
        history.Add("0001", "create widgets", "CREATE TABLE Widgets (Id INTEGER PRIMARY KEY);");
        history.Add(
            "0002",
            "split name",
            "CREATE TABLE WidgetCopies (Id INTEGER PRIMARY KEY); INSERT INTO NoSuchTable VALUES (1);");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await MotteDbMigrator.RunAsync(provider, null, TestContext.Current.CancellationToken));
        Assert.Contains("SQL migrations failed for tenant host", failure.Message, StringComparison.Ordinal);
        Assert.Contains("orders:0002", failure.InnerException!.Message, StringComparison.Ordinal);

        // The first script committed with its row, so a rerun resumes here rather than replaying it.
        Assert.True(await TableExistsAsync(provider, "Widgets"));
        Assert.Equal(1, await CountAsync(provider, "MotteSqlMigration"));

        // The failed script's own DDL rolled back with its version row: no half-applied table, and the
        // rerun is not told the table already exists.
        Assert.False(await TableExistsAsync(provider, "WidgetCopies"));
        history.RemoveAt(1);
        var resumed = await MotteDbMigrator.RunAsync(provider, null, TestContext.Current.CancellationToken);
        Assert.Equal([], resumed.SqlMigrations);
    }

    [Fact]
    public async Task DuplicateVersionsInOneHistoryAreRefused()
    {
        using var provider = Build(out var history);
        history.Add("0001", "first", "CREATE TABLE A1 (Id INTEGER PRIMARY KEY);");
        history.Add("0001", "also first", "CREATE TABLE A2 (Id INTEGER PRIMARY KEY);");

        var failure = await Assert.ThrowsAsync<MotteSqlMigrationException>(
            async () => await MotteDbMigrator.RunAsync(provider, null, TestContext.Current.CancellationToken));
        Assert.Contains("more than once", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmbeddedScripts_AreReadFromTheAssemblyAndNamedByConvention()
    {
        using var provider = Build(out _, probe: false);

        // The test assembly ships Migrations/0001__create_probe_table.sql as an embedded resource.
        var contributor = provider.GetServices<IMotteSqlMigrationContributor>()
            .OfType<EmbeddedSqlMigrationContributor>()
            .Single();
        var migrations = contributor.GetMigrations();
        var migration = Assert.Single(migrations);
        Assert.Equal("0001", migration.Version);
        Assert.Equal("create probe table", migration.Name);
        Assert.Equal(MotteSqlMigration.ComputeChecksum(migration.Sql), migration.Checksum);

        var report = await MotteDbMigrator.RunAsync(provider, null, TestContext.Current.CancellationToken);
        Assert.Contains(report.SqlMigrations, static key => key.EndsWith(":0001", StringComparison.Ordinal));
    }

    [Fact]
    public void ScriptsAreSplitIntoStatements()
    {
        // A batched command is not portable: some servers run only the first statement, which would record a
        // migration as applied while half of it never ran. The splitter has to keep semicolons that are part
        // of the text, not separators.
        Assert.Equal(
            ["SELECT 1", "SELECT 2"],
            MotteSqlScript.SplitStatements("SELECT 1; SELECT 2;"));
        Assert.Equal(
            ["INSERT INTO T (Note) VALUES ('a;b')"],
            MotteSqlScript.SplitStatements("INSERT INTO T (Note) VALUES ('a;b');"));
        // A line comment is stripped, and its semicolon must not end the statement early.
        Assert.Equal(
            ["SELECT 1", "SELECT 2"],
            MotteSqlScript.SplitStatements("SELECT 1 -- trailing; comment\n; SELECT 2"));
        // A block comment is dropped on the way out: the server does not need it, and a semicolon
        // inside one must not split the statement.
        Assert.Equal(
            ["SELECT  1"],
            MotteSqlScript.SplitStatements("SELECT /* a; b */ 1;"));
        // It is removed with a space rather than with nothing: a comment can sit between two tokens with no
        // whitespace on either side, and dropping it there welds SELECT to 1.
        Assert.Equal(
            ["SELECT 1", "SELECT 2"],
            MotteSqlScript.SplitStatements("SELECT/* a */1;SELECT 2"));
        Assert.Equal(
            ["SELECT 1"],
            MotteSqlScript.SplitStatements("/* leading */ SELECT 1"));
        Assert.Equal([], MotteSqlScript.SplitStatements("  ;  ;\n"));
    }

    [Fact]
    public void ChecksumIgnoresLineEndingDifferences()
    {
        var unix = "CREATE TABLE T (Id INTEGER);\n";
        var windows = "CREATE TABLE T (Id INTEGER);\r\n";

        // A checkout on another operating system is not a change to the migration.
        Assert.Equal(MotteSqlMigration.ComputeChecksum(unix), MotteSqlMigration.ComputeChecksum(windows));
    }

    ServiceProvider Build(out ListMigrationContributor history, bool probe = true)
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddLogging();
        services.AddMotteApplication<SqlMigrationHostModule>();
        services.AddMotteQuickSqlOrm(DbKind.Sqlite, $"Data Source={_database}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });
        history = new ListMigrationContributor();
        if (probe)
        {
            services.AddMotteSqlMigrations(history);
        }
        else
        {
            services.AddMotteSqlMigrations<MotteSqlMigrationTests>();
        }

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        MotteQuickSqlSchema.SyncStructureAsync(provider).GetAwaiter().GetResult();
        return provider;
    }

    async Task<bool> TableExistsAsync(ServiceProvider provider, string table)
    {
        using var scope = provider.CreateScope();
        var orm = scope.ServiceProvider.GetRequiredService<QuickSqlOrm>();
        var rows = await orm.Ado.QueryAsync<int>($"SELECT COUNT(*) AS Value FROM sqlite_master WHERE type='table' AND name='{table}'");

        return rows.Single() > 0;
    }

    async Task<int> CountAsync(ServiceProvider provider, string table)
    {
        using var scope = provider.CreateScope();
        var orm = scope.ServiceProvider.GetRequiredService<QuickSqlOrm>();
        var rows = await orm.Ado.QueryAsync<int>($"SELECT COUNT(*) AS Value FROM {table}");
        return rows.Single();
    }

    /// <summary>A history the test controls statement by statement, including the ones that fail.</summary>
    sealed class ListMigrationContributor : IMotteSqlMigrationContributor
    {
        readonly List<MotteSqlMigration> migrations = [];

        public string Name => "orders";

        public IReadOnlyList<MotteSqlMigration> GetMigrations() => [.. migrations];

        public void Add(string version, string name, string sql) =>
            migrations.Add(new MotteSqlMigration(version, name, sql, MotteSqlMigration.ComputeChecksum(sql)));

        public void RemoveAt(int index) => migrations.RemoveAt(index);

        public void Replace(string version, string sql)
        {
            var index = migrations.FindIndex(migration => migration.Version == version);
            migrations[index] = migrations[index] with { Sql = sql, Checksum = MotteSqlMigration.ComputeChecksum(sql) };
        }
    }
}

[DependsOn(typeof(MotteQuickSqlModule), typeof(MotteMultiTenancyModule), typeof(MotteSecurityModule))]
sealed class SqlMigrationHostModule : MotteModule;
