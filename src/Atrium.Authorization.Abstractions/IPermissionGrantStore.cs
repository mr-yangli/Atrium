using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>A stored permission decision for one resource.</summary>
/// <param name="PermissionName">Permission the record is about.</param>
/// <param name="IsGranted">
/// <see langword="true"/> grants the permission, <see langword="false"/> denies it. A denial outranks a
/// grant from another provider, so a tenant or role restriction does not need every grant edited.
/// </param>
public readonly record struct PermissionGrantRecord(string PermissionName, bool IsGranted);

/// <summary>Lookup for stored grants.</summary>
/// <param name="TenantId">Tenant scope, or <see langword="null"/> for host-wide records.</param>
/// <param name="ProviderName">Provider being consulted, such as <c>R</c> for roles.</param>
/// <param name="ResourceIds">Subjects of the grants, such as role names or user identifiers.</param>
/// <param name="PermissionNames">Permissions the caller needs, so a store can fetch a bounded set.</param>
public readonly record struct PermissionGrantQuery(
    long? TenantId,
    string ProviderName,
    IReadOnlyCollection<string> ResourceIds,
    IReadOnlyCollection<string> PermissionNames);

/// <summary>Reads stored permission grants, implemented by the identity persistence layer.</summary>
/// <remarks>
/// The query is batched deliberately: a permission check runs on many endpoints, and a store that ignored
/// <see cref="PermissionGrantQuery.PermissionNames"/> would load every grant row on each request. Keeping
/// the contract here lets identity supply the data without referencing the policy engine.
/// </remarks>
public interface IPermissionGrantStore
{
    /// <summary>Finds the grants that apply to the queried resources.</summary>
    ValueTask<IReadOnlyList<PermissionGrantRecord>> FindAsync(
        PermissionGrantQuery query,
        CancellationToken cancellationToken);
}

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
