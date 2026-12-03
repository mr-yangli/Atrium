namespace Atrium.MultiTenancy;

/// <summary>Declares where a tenant's business data is stored.</summary>
public enum TenantStorageMode
{
    /// <summary>The tenant shares the application database; rows carry a tenant identifier.</summary>
    SharedDatabase = 0,

    /// <summary>The tenant is routed to a dedicated database connection.</summary>
    DatabasePerTenant = 1,
}
