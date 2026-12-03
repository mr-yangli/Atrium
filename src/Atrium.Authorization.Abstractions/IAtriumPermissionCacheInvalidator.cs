using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>Invalidates cached permission decisions after grant or role data changes.</summary>
/// <remarks>
/// Grant writes must call this; a cache without an invalidation path turns a revoked permission into
/// access that survives until the entry expires. Implementations are process local unless the host
/// supplies a shared signal, so cache lifetimes stay short.
/// </remarks>
public interface IAtriumPermissionCacheInvalidator
{
    /// <summary>Drops every cached entry for one subject, across tenants.</summary>
    ValueTask InvalidateUserAsync(string userId, CancellationToken cancellationToken);

    /// <summary>Drops every cached entry inside one tenant; pass <see langword="null"/> for the host scope.</summary>
    ValueTask InvalidateTenantAsync(long? tenantId, CancellationToken cancellationToken);

    /// <summary>Drops everything, for changes whose tenant scope is unknown, such as a renamed role.</summary>
    ValueTask InvalidateAllAsync(CancellationToken cancellationToken);
}
