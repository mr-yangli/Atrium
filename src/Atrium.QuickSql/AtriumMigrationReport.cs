namespace Atrium.QuickSql;

/// <summary>What a migration run did.</summary>
/// <param name="SchemaSynced">Whether the schema pass ran.</param>
/// <param name="SqlMigrations">SQL scripts applied by this run, as <c>{contributor}:{version}</c>. A script
/// already recorded on this database is absent, which is what makes a rerun report something different from a
/// first run rather than the same list twice.</param>
/// <param name="Executed">Names of the contributors that actually ran, in order.</param>
/// <param name="Skipped">Contributors skipped because their version was already recorded.</param>
public readonly record struct AtriumMigrationReport(
    bool SchemaSynced,
    IReadOnlyList<string> SqlMigrations,
    IReadOnlyList<string> Executed,
    int Skipped)
{
    /// <summary>How many contributors were considered.</summary>
    public int Total => Executed.Count + Skipped;
}
