namespace Atrium.MultiTenancy;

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
