using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Atrium.QuickSql;

/// <summary>Resolves tenant databases from <see cref="AtriumQuickSqlOptions"/> or the host configuration.</summary>
public sealed class ConfigurationTenantConnectionStringResolver : ITenantConnectionStringResolver
{
    readonly AtriumQuickSqlOptions _options;
    readonly IConfiguration? _configuration;

    /// <summary>Creates a resolver from the configured tenant connection strings.</summary>
    public ConfigurationTenantConnectionStringResolver(
        IOptions<AtriumQuickSqlOptions> options,
        IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _configuration = configuration;
    }

    /// <summary>Returns the connection string registered for the tenant's <c>ConnectionStringName</c>, failing when a dedicated-database tenant has none rather than falling back to the shared database.</summary>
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
