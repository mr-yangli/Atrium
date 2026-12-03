namespace Atrium.MultiTenancy;

/// <summary>Claim type carrying the tenant a token was issued for.</summary>
public static class AtriumTenantClaimTypes
{
    /// <summary>Tenant identifier claim, stored as an invariant culture decimal string.</summary>
    public const string TenantId = "tenant";
}
