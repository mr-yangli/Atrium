namespace Atrium.MultiTenancy;

/// <summary>Records how the tenant candidate for the current scope was obtained.</summary>
public enum TenantResolveSource
{
    /// <summary>No tenant was resolved; the host scope is used.</summary>
    None = 0,

    /// <summary>Trusted host or sub-domain mapping.</summary>
    Domain = 1,

    /// <summary>Tenant claim of an already authenticated token.</summary>
    Claim = 2,

    /// <summary>Request header supplied by the client.</summary>
    Header = 3,

    /// <summary>Query string value supplied by the client.</summary>
    QueryString = 4,

    /// <summary>Route value supplied by the client.</summary>
    RouteValue = 5,

    /// <summary>Explicitly set by trusted framework or application code, such as a job scope.</summary>
    Explicit = 6,
}

/// <summary>Trust classification for <see cref="TenantResolveSource"/>.</summary>
public static class TenantResolveSources
{
    /// <summary>
    /// Gets whether the source originates from untrusted client input and therefore requires
    /// membership validation against the authenticated subject before it becomes the current tenant.
    /// </summary>
    public static bool RequiresMembershipCheck(TenantResolveSource source) => source switch
    {
        TenantResolveSource.Header => true,
        TenantResolveSource.QueryString => true,
        TenantResolveSource.RouteValue => true,
        _ => false,
    };
}
