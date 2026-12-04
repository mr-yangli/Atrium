namespace Atrium.Authorization;

/// <summary>
/// Cache of effective permission sets, with pattern-based invalidation.
/// </summary>
/// <remarks>
/// <para>
/// Values are stored by reference; callers must treat a set returned by <see cref="GetAsync"/> as
/// read-only. Keys carry the invalidation epoch, the tenant and the subject, so a decision computed in the
/// host scope can never be reused inside a tenant, and either dimension can be dropped alone by pattern.
/// Tenant segment <c>t0</c> stands for the host scope, and QuickId never issues identifier 0.
/// </para>
/// <para>
/// The epoch is what makes invalidation safe against an in-flight computation. A revocation that deletes a
/// key does not stop the read that had already begun from finishing and writing its now-stale answer back —
/// with a plain key that stale answer then survives the whole configured lifetime. Writing under the epoch
/// the reader observed puts that late answer in a namespace nobody reads any more, so it expires on its own
/// instead of granting a revoked permission.
/// </para>
/// </remarks>
public interface IAtriumPermissionCache
{
    /// <summary>
    /// Current invalidation epoch for a tenant scope. Read it once per decision and pass it to
    /// <see cref="GetAsync"/> and <see cref="SetAsync"/>; a write under a superseded epoch is inert.
    /// </summary>
    ValueTask<long> GetEpochAsync(long? tenantId, CancellationToken cancellationToken);

    /// <summary>Reads a subject's granted permission names, or <see langword="null"/> on a miss.</summary>
    ValueTask<HashSet<string>?> GetAsync(
        long? tenantId,
        string? userId,
        long epoch,
        CancellationToken cancellationToken);

    /// <summary>Stores a subject's granted permission names under the epoch the read used.</summary>
    ValueTask SetAsync(
        long? tenantId,
        string? userId,
        long epoch,
        HashSet<string> permissionNames,
        CancellationToken cancellationToken);

    /// <summary>Drops every cached entry for one subject, across tenants.</summary>
    ValueTask InvalidateUserAsync(string userId, CancellationToken cancellationToken);

    /// <summary>Drops every cached entry inside one tenant; pass <see langword="null"/> for the host scope.</summary>
    ValueTask InvalidateTenantAsync(long? tenantId, CancellationToken cancellationToken);

    /// <summary>Drops everything, for changes whose tenant scope is unknown, such as a renamed role.</summary>
    ValueTask InvalidateAllAsync(CancellationToken cancellationToken);
}
