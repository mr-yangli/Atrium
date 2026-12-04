namespace Atrium.MultiTenancy;

/// <summary>Resolves and validates the tenant for the current operation.</summary>
public interface ITenantResolver
{
    /// <summary>
    /// Runs the configured contributors and validates untrusted candidates against the authenticated
    /// subject. A candidate that fails validation is recorded as a rejection, which the HTTP layer answers
    /// with 403: falling back to the host scope would silently widen what the request may reach, which is
    /// the opposite of what a failed lookup should mean.
    /// </summary>
    ValueTask<TenantResolution> ResolveAsync(CancellationToken cancellationToken);
}
