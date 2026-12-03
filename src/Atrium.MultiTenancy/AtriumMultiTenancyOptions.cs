namespace Atrium.MultiTenancy;

/// <summary>Configuration for tenant registration and selection.</summary>
public sealed class AtriumMultiTenancyOptions
{
    /// <summary>Default request header carrying a tenant candidate.</summary>
    public const string DefaultHeaderName = "__tenant";

    /// <summary>Default query string key carrying a tenant candidate.</summary>
    public const string DefaultQueryStringKey = "__tenant";

    /// <summary>Tenants known to the configuration backed store.</summary>
    public List<TenantDefinition> Tenants { get; } = [];

    /// <summary>Trusted host to tenant mappings, evaluated before client supplied candidates.</summary>
    public List<TenantDomainMapping> DomainMappings { get; } = [];

    /// <summary>Gets or sets the request header name holding a tenant candidate.</summary>
    public string HeaderName { get; set; } = DefaultHeaderName;

    /// <summary>Gets or sets the query string key holding a tenant candidate.</summary>
    public string QueryStringKey { get; set; } = DefaultQueryStringKey;

    /// <summary>
    /// Gets or sets whether a header or query string value may select a tenant. Disabled by default:
    /// a client chosen tenant always needs an authenticated subject that is verified as its member.
    /// </summary>
    public bool AllowClientTenantSelection { get; set; }

    /// <summary>
    /// Gets or sets whether the tenant claim of an authenticated principal is used as the tenant when
    /// the request does not select one. A claim never authorizes a different tenant than its own token.
    /// </summary>
    public bool ResolveFromUserClaim { get; set; } = true;

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(HeaderName);
        ArgumentException.ThrowIfNullOrWhiteSpace(QueryStringKey);

        var identifiers = new HashSet<long>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tenant in Tenants)
        {
            tenant.Validate();
            if (!identifiers.Add(tenant.Id))
            {
                throw new InvalidOperationException($"Tenant identifier '{tenant.Id}' is registered more than once.");
            }

            if (!keys.Add(tenant.Key))
            {
                throw new InvalidOperationException($"Tenant key '{tenant.Key}' is registered more than once.");
            }
        }

        var knownKeys = keys;
        foreach (var mapping in DomainMappings)
        {
            mapping.Validate();
            if (!knownKeys.Contains(mapping.TenantKey))
            {
                throw new InvalidOperationException(
                    $"Domain mapping for host '{mapping.Host}' points to unknown tenant key '{mapping.TenantKey}'.");
            }
        }
    }
}
