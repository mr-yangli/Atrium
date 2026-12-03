namespace Atrium.MultiTenancy;

/// <summary>Outcome of one tenant resolution contributor.</summary>
/// <param name="Kind">What the contributor concluded.</param>
/// <param name="Tenant">The resolved tenant; only set when <paramref name="Kind"/> is
/// <see cref="TenantResolveOutcomeKind.Tenant"/>.</param>
/// <param name="Source">Where the candidate came from, which determines the trust requirement.</param>
public readonly record struct TenantResolveOutcome(
    TenantResolveOutcomeKind Kind,
    TenantInfo? Tenant,
    TenantResolveSource Source)
{
    /// <summary>Signal that the contributor found no tenant information.</summary>
    public static TenantResolveOutcome NotHandled { get; } =
        new(TenantResolveOutcomeKind.NotHandled, null, TenantResolveSource.None);

    /// <summary>Signal that this contributor selected the host scope deliberately.</summary>
    public static TenantResolveOutcome Host(TenantResolveSource source) =>
        new(TenantResolveOutcomeKind.Host, null, source);

    /// <summary>Signal that this contributor resolved the given tenant.</summary>
    public static TenantResolveOutcome Resolved(TenantInfo tenant, TenantResolveSource source)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return new TenantResolveOutcome(TenantResolveOutcomeKind.Tenant, tenant, source);
    }

    /// <summary>Signal that the request referenced a tenant that cannot be resolved.</summary>
    public static TenantResolveOutcome Unknown(TenantResolveSource source) =>
        new(TenantResolveOutcomeKind.Unknown, null, source);
}
