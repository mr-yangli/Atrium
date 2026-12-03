namespace Atrium.MultiTenancy;

/// <summary>Immutable tenant record produced by a tenant store.</summary>
/// <param name="Id">Stable tenant identifier used as the data isolation key.</param>
/// <param name="Key">Stable key used by domain and explicit request resolution.</param>
/// <param name="Name">Display name.</param>
/// <param name="StorageMode">Database routing strategy for this tenant.</param>
/// <param name="ConnectionStringName">
/// Configuration key of the tenant database; required for <see cref="TenantStorageMode.DatabasePerTenant"/>
/// and never a client supplied value.
/// </param>
public sealed record TenantInfo(
    long Id,
    string Key,
    string Name,
    TenantStorageMode StorageMode = TenantStorageMode.SharedDatabase,
    string? ConnectionStringName = null)
{
    /// <summary>Determines whether this tenant shares the application database.</summary>
    public bool IsSharedDatabase => StorageMode == TenantStorageMode.SharedDatabase;
}
