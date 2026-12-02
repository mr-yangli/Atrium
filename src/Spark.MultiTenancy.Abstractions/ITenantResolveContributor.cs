namespace Spark.MultiTenancy;

/// <summary>Outcome of one tenant resolution contributor.</summary>
/// <param name="Handled">Whether the contributor produced a decision and the chain must stop.</param>
/// <param name="Tenant">The resolved tenant, when <paramref name="Handled"/> is <see langword="true"/>.</param>
/// <param name="Source">Where the candidate came from, which determines the trust requirement.</param>
public readonly record struct TenantResolveOutcome(bool Handled, TenantInfo? Tenant, TenantResolveSource Source)
{
    /// <summary>Signal that the contributor found no tenant information.</summary>
    public static TenantResolveOutcome NotHandled { get; } = new(false, null, TenantResolveSource.None);

    /// <summary>Signal that this contributor selected the host scope deliberately.</summary>
    public static TenantResolveOutcome Host(TenantResolveSource source) => new(true, null, source);

    /// <summary>Signal that this contributor resolved the given tenant.</summary>
    public static TenantResolveOutcome Resolved(TenantInfo tenant, TenantResolveSource source) => new(true, tenant, source);
}

/// <summary>Ambient services available to tenant resolution contributors.</summary>
public interface ITenantResolveContext
{
    /// <summary>Gets the scope services used to obtain request specific abstractions.</summary>
    IServiceProvider Services { get; }

    /// <summary>Gets the cancellation token governing the current operation.</summary>
    CancellationToken CancellationToken { get; }
}

/// <summary>Contributes a tenant candidate during resolution.</summary>
/// <remarks>
/// Contributors run in registration order and the first handled outcome wins. A contributor must not
/// promote untrusted client input into a tenant; the pipeline validates those sources afterwards.
/// </remarks>
public interface ITenantResolveContributor
{
    /// <summary>Attempts to resolve a tenant for the current context.</summary>
    ValueTask<TenantResolveOutcome> ResolveAsync(ITenantResolveContext context, CancellationToken cancellationToken);
}

/// <summary>Resolves and validates the tenant for the current operation.</summary>
public interface ITenantResolver
{
    /// <summary>
    /// Runs the configured contributors and validates untrusted candidates against the authenticated
    /// subject. An untrusted candidate that fails validation resolves to the host, never to the tenant.
    /// </summary>
    ValueTask<TenantResolution> ResolveAsync(CancellationToken cancellationToken);
}

/// <summary>Recorded facts of a completed tenant resolution.</summary>
/// <param name="Tenant">The tenant that became current, or <see langword="null"/> for the host.</param>
/// <param name="Source">Where the candidate came from.</param>
/// <param name="IsValidated">
/// Whether the candidate was checked against a trusted source: an authenticated claim, a trusted
/// domain mapping, or a verified subject membership.
/// </param>
/// <param name="FailureReason">
/// Safe, non-echoing reason for a rejected candidate, or <see langword="null"/> when none applies.
/// </param>
public sealed record TenantResolution(
    TenantInfo? Tenant,
    TenantResolveSource Source,
    bool IsValidated,
    string? FailureReason = null)
{
    /// <summary>Gets whether the resolution selected a tenant.</summary>
    public bool IsAvailable => Tenant is not null;
}

/// <summary>Exposes the tenant resolution facts recorded for the current scope.</summary>
public interface ITenantResolutionContext
{
    /// <summary>Gets the recorded resolution, or <see langword="null"/> before resolution runs.</summary>
    TenantResolution? Resolution { get; }
}
