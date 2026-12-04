using Microsoft.Extensions.Options;

namespace Atrium.MultiTenancy;

/// <summary>
/// Tenant registrations declared in host configuration, or bound from a configuration section.
/// </summary>
/// <remarks>
/// Disabled tenants are absent from every lookup, so a stale token or mapping for a disabled tenant
/// resolves to nothing instead of an inert tenant context. Hosts with tenant rows in a database should
/// replace this store and keep the same disabled semantics.
/// </remarks>
public sealed class ConfigurationTenantStore : ITenantStore
{
    readonly Dictionary<long, TenantInfo> _byId;
    readonly Dictionary<string, TenantInfo> _byKey;
    readonly TenantInfo[] _tenants;

    /// <summary>Creates a store over the configured tenant list.</summary>
    public ConfigurationTenantStore(IOptions<AtriumMultiTenancyOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var configured = options.Value;
        configured.Validate();

        var tenants = new List<TenantInfo>(configured.Tenants.Count);
        _byId = [];
        _byKey = new Dictionary<string, TenantInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in configured.Tenants)
        {
            if (!definition.IsEnabled)
            {
                continue;
            }

            var tenant = definition.ToTenantInfo();
            tenants.Add(tenant);
            _byId[tenant.Id] = tenant;
            _byKey[tenant.Key] = tenant;
        }

        _tenants = [.. tenants];
    }

    /// <inheritdoc />
    public ValueTask<TenantInfo?> FindByKeyAsync(string key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_byKey.GetValueOrDefault(key));
    }

    /// <inheritdoc />
    public ValueTask<TenantInfo?> FindByIdAsync(long id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_byId.GetValueOrDefault(id));
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<TenantInfo>> GetListAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IReadOnlyList<TenantInfo>>(_tenants);
    }
}
