namespace Atrium.MultiTenancy;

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
