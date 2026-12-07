namespace Motte.MultiTenancy;

/// <summary>Claim type carrying the tenant a token was issued for.</summary>
public static class MotteTenantClaimTypes
{
    /// <summary>Tenant identifier claim, stored as an invariant culture decimal string.</summary>
    public const string TenantId = "tenant";
}
