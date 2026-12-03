using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Atrium.QuickSql;

/// <summary>Selects the database connection string for a resolved tenant.</summary>
public interface ITenantConnectionStringResolver
{
    /// <summary>
    /// Returns the connection string for the tenant. Must fail when a
    /// <see cref="MultiTenancy.TenantStorageMode.DatabasePerTenant"/> tenant has no configured database;
    /// falling back to the shared host database would serve one tenant from another's storage.
    /// </summary>
    string Resolve(MultiTenancy.TenantInfo tenant);
}
