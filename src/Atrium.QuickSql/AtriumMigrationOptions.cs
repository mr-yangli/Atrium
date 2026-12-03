namespace Atrium.QuickSql;

/// <summary>Controls one migration run.</summary>
public sealed class AtriumMigrationOptions
{
    /// <summary>Whether contributor tables are created or updated first.</summary>
    public bool SyncSchema { get; set; } = true;

    /// <summary>Whether data seed contributors run after the schema pass.</summary>
    public bool SeedData { get; set; } = true;

    /// <summary>
    /// Tenant identifiers to seed, with <see langword="null"/> meaning the host scope. Only the host is
    /// seeded by default: tenant onboarding is a business event, and a migration that quietly touched every
    /// tenant's data would be hard to reason about after the fact.
    /// </summary>
    public IReadOnlyList<long?> TenantTargets { get; set; } = [null];

    /// <summary>Principal recorded as the actor for seeded rows.</summary>
    public string SystemPrincipalName { get; set; } = "db-migrator";
}
