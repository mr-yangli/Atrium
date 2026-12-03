namespace Atrium.MultiTenancy;

/// <summary>Resolves and validates the tenant for the current operation.</summary>
public interface ITenantResolver
{
    /// <summary>
    /// Runs the configured contributors and validates untrusted candidates against the authenticated
    /// subject. An untrusted candidate that fails validation resolves to the host, never to the tenant.
    /// </summary>
    ValueTask<TenantResolution> ResolveAsync(CancellationToken cancellationToken);
}
