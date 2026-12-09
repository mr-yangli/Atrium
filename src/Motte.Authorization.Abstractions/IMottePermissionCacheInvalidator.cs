namespace Motte.Authorization;

/// <summary>Invalidates cached permission decisions after grant or role data changes.</summary>
/// <remarks>
/// Grant writes must call this; a cache without an invalidation path turns a revoked permission into
/// access that survives until the entry expires. Implementations are process local unless the host
/// supplies a shared signal, so cache lifetimes stay short.
/// </remarks>
public interface IMottePermissionCacheInvalidator
{
    /// <summary>
    /// Drops every cached entry for one subject, across tenants, and moves that subject's generation so a
    /// decision still being computed anywhere becomes unreachable when it arrives.
    /// </summary>
    /// <remarks>
    /// The sweep is a pattern delete over the subject's keys in every tenant, and the generation is what
    /// makes it safe against an in-flight computation: the reader caches under the generation it observed
    /// before evaluating, so a late answer is written to a token no reader asks for any more and expires on
    /// its own. Neither half depends on the caller's ambient tenant, which is what lets a host-scope job or
    /// work inside a cross-tenant session retire a subject it does not share a scope with.
    /// </remarks>
    ValueTask InvalidateUserAsync(string userId, CancellationToken cancellationToken);

    /// <summary>Drops every cached entry inside one tenant; pass <see langword="null"/> for the host scope.</summary>
    ValueTask InvalidateTenantAsync(long? tenantId, CancellationToken cancellationToken);

    /// <summary>Drops everything, for changes whose tenant scope is unknown, such as a renamed role.</summary>
    ValueTask InvalidateAllAsync(CancellationToken cancellationToken);
}
