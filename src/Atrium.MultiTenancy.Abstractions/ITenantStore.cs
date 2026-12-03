namespace Atrium.MultiTenancy;

/// <summary>Reads tenant registrations from the configured source.</summary>
/// <remarks>
/// Implementations may cache, but must return a tenant only when it is enabled and consistent with
/// the configured storage mode. Tenant connection strings come from protected configuration.
/// </remarks>
public interface ITenantStore
{
    /// <summary>Finds a tenant by its stable key, or <see langword="null"/> when unknown.</summary>
    ValueTask<TenantInfo?> FindByKeyAsync(string key, CancellationToken cancellationToken);

    /// <summary>Finds a tenant by its identifier, or <see langword="null"/> when unknown.</summary>
    ValueTask<TenantInfo?> FindByIdAsync(long id, CancellationToken cancellationToken);

    /// <summary>Lists all known tenants for startup checks and host tooling.</summary>
    ValueTask<IReadOnlyList<TenantInfo>> GetListAsync(CancellationToken cancellationToken);
}
