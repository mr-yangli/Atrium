using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Spark.QuickSql;

/// <summary>How Spark configures a QuickSql assembly root.</summary>
public sealed class SparkQuickSqlOptions
{
    /// <summary>
    /// Gets or sets whether every query, chained update, and chained delete on <see cref="Data.ITenantEntity"/>
    /// is constrained to the ambient tenant. Registered as mandatory, so it cannot be switched off with
    /// <c>IgnoreQueryFilters()</c>.
    /// </summary>
    public bool ApplyTenantFilters { get; set; } = true;

    /// <summary>Gets or sets whether <see cref="Data.ISoftDelete"/> deletes become logical updates.</summary>
    public bool ApplySoftDelete { get; set; } = true;

    /// <summary>Gets or sets whether creation and modification audit columns are filled by the framework.</summary>
    public bool ApplyAuditFields { get; set; } = true;

    /// <summary>
    /// Gets or sets whether a write whose tenant disagrees with the ambient tenant is refused.
    /// Turning this off lets code move rows between tenants and belongs in reviewed migration paths only.
    /// </summary>
    public bool RejectForeignTenantWrites { get; set; } = true;

    /// <summary>
    /// Tenant connection strings keyed by <see cref="MultiTenancy.TenantInfo.ConnectionStringName"/>, used
    /// when the host does not keep them in the standard <c>ConnectionStrings</c> configuration section.
    /// </summary>
    public Dictionary<string, string> TenantConnectionStrings { get; } = [];
}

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

/// <summary>Resolves tenant databases from <see cref="SparkQuickSqlOptions"/> or the host configuration.</summary>
public sealed class ConfigurationTenantConnectionStringResolver : ITenantConnectionStringResolver
{
    readonly SparkQuickSqlOptions _options;
    readonly IConfiguration? _configuration;

    public ConfigurationTenantConnectionStringResolver(
        IOptions<SparkQuickSqlOptions> options,
        IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _configuration = configuration;
    }

    public string Resolve(MultiTenancy.TenantInfo tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        var name = tenant.ConnectionStringName;
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException(
                $"Tenant '{tenant.Key}' is registered for a dedicated database but names no connection string.");
        }

        if (_options.TenantConnectionStrings.TryGetValue(name, out var configured)
            && !string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        var fromConfiguration = _configuration?.GetConnectionString(name);
        return string.IsNullOrWhiteSpace(fromConfiguration)
            ? throw new InvalidOperationException(
                $"No connection string '{name}' is available for tenant '{tenant.Key}'.")
            : fromConfiguration;
    }
}

/// <summary>Thrown when a write would move data across tenant boundaries.</summary>
public sealed class SparkTenantIsolationException(string message) : InvalidOperationException(message);
