namespace Atrium.MultiTenancy;

/// <summary>What a contributor concluded about the tenant for the current request.</summary>
public enum TenantResolveOutcomeKind
{
    /// <summary>The contributor saw no tenant information; the next contributor decides.</summary>
    NotHandled = 0,

    /// <summary>The contributor deliberately selected the host scope.</summary>
    Host = 1,

    /// <summary>The contributor resolved a tenant that still has to pass trust validation.</summary>
    Tenant = 2,

    /// <summary>
    /// The request named a tenant that is unknown or disabled. This is a rejection rather than a miss:
    /// answering it with the host scope would hand the caller a wider visibility than it requested.
    /// </summary>
    Unknown = 3,
}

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
/// Contributors run in registration order and the first outcome other than
/// <see cref="TenantResolveOutcomeKind.NotHandled"/> wins. A contributor must not promote untrusted
/// client input into a tenant; the pipeline validates those sources afterwards.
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

    /// <summary>
    /// Gets whether a candidate was refused. A refusal must not be downgraded to the host scope, because
    /// the caller explicitly asked for a tenant the framework could not authorize.
    /// </summary>
    public bool IsRejected => !IsValidated && FailureReason is not null;
}

/// <summary>Exposes the tenant resolution facts recorded for the current scope.</summary>
public interface ITenantResolutionContext
{
    /// <summary>Gets the recorded resolution, or <see langword="null"/> before resolution runs.</summary>
    TenantResolution? Resolution { get; }
}
