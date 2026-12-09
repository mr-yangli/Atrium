namespace Motte.Authorization;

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
/// The state token is what makes invalidation safe against an in-flight computation. A revocation that
/// deletes a key does not stop the read that had already begun from finishing and writing its now-stale
/// answer back — with a plain key that stale answer then survives the whole configured lifetime. Writing
/// under the token the reader observed puts that late answer in a namespace nobody reads any more, so it
/// expires on its own instead of granting a revoked permission. The token is a pair: a tenant epoch covers
/// decisions that change together (a role or a definition), and a per-subject generation covers the sweep
/// that reaches one subject through every tenant it may have been cached in.
/// </para>
/// </remarks>
public interface IMottePermissionCache
{
    /// <summary>
    /// Current invalidation epoch for a tenant scope. <see cref="GetStateAsync"/> is what a call site that
    /// evaluates a named subject wants; this is its tenant half.
    /// </summary>
    ValueTask<long> GetEpochAsync(long? tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// The state token a decision must be cached under: the tenant's epoch folded with the subject's own
    /// generation. Prefer it over <see cref="GetEpochAsync"/> at call sites that evaluate a named subject.
    /// </summary>
    /// <remarks>
    /// The tenant epoch alone cannot guard a subject sweep. <see cref="InvalidateUserAsync"/> deletes that
    /// subject's keys in every tenant, but a counter belongs to one tenant, so whoever calls it from a
    /// different scope — a host maintenance job, work inside a cross-tenant session — moves a counter that
    /// the tenant being read never consults, and a decision computed before the call writes its stale
    /// answer straight back. A per-subject generation is the one counter that every key for that subject
    /// consults, in whichever tenant it was written.
    /// </remarks>
    ValueTask<long> GetStateAsync(long? tenantId, string? userId, CancellationToken cancellationToken)
        // Implementations that only keep a tenant epoch behave exactly as before: they cache under the
        // epoch, and a cross-scope subject invalidation stays best-effort for them.
        => GetEpochAsync(tenantId, cancellationToken);

    /// <summary>Reads a subject's granted permission names, or <see langword="null"/> on a miss.</summary>
    /// <param name="tenantId">Tenant scope, or <see langword="null"/> for the host.</param>
    /// <param name="userId">Subject identifier, or <see langword="null"/> for an anonymous decision.</param>
    /// <param name="state">The token from <see cref="GetStateAsync"/>, captured before the decision was computed.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    ValueTask<HashSet<string>?> GetAsync(
        long? tenantId,
        string? userId,
        long state,
        CancellationToken cancellationToken);

    /// <summary>
    /// Stores a subject's granted permission names under the state token the read used, so a write carrying
    /// a superseded token lands where no reader looks.
    /// </summary>
    ValueTask SetAsync(
        long? tenantId,
        string? userId,
        long state,
        HashSet<string> permissionNames,
        CancellationToken cancellationToken);

    /// <summary>Drops every cached entry for one subject, across tenants.</summary>
    ValueTask InvalidateUserAsync(string userId, CancellationToken cancellationToken);

    /// <summary>Drops every cached entry inside one tenant; pass <see langword="null"/> for the host scope.</summary>
    ValueTask InvalidateTenantAsync(long? tenantId, CancellationToken cancellationToken);

    /// <summary>Drops everything, for changes whose tenant scope is unknown, such as a renamed role.</summary>
    ValueTask InvalidateAllAsync(CancellationToken cancellationToken);
}
