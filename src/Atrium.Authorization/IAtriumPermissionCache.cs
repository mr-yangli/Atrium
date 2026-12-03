using System.Globalization;
using Microsoft.Extensions.Options;
using Atrium.Caching;
using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>
/// Cache of effective permission sets, with pattern-based invalidation.
/// </summary>
/// <remarks>
/// Values are stored by reference; callers must treat a set returned by <see cref="GetAsync"/> as
/// read-only. Keys carry the tenant and the subject, so a decision computed in the host scope can never be
/// reused inside a tenant, and either dimension can be dropped alone by pattern. Because invalidation is a
/// removal rather than a process-local counter, a shared cache provider propagates it to every instance;
/// with the in-process provider it stays local, which is why the configured lifetime also stays short.
/// Tenant segment <c>t0</c> stands for the host scope, and QuickId never issues identifier 0.
/// </remarks>
public interface IAtriumPermissionCache
{
    /// <summary>Reads a subject's granted permission names, or <see langword="null"/> on a miss.</summary>
    ValueTask<HashSet<string>?> GetAsync(long? tenantId, string? userId, CancellationToken cancellationToken);

    /// <summary>Stores a subject's granted permission names.</summary>
    ValueTask SetAsync(
        long? tenantId,
        string? userId,
        HashSet<string> permissionNames,
        CancellationToken cancellationToken);

    /// <summary>Drops every cached entry for one subject, across tenants.</summary>
    ValueTask InvalidateUserAsync(string userId, CancellationToken cancellationToken);

    /// <summary>Drops every cached entry inside one tenant; pass <see langword="null"/> for the host scope.</summary>
    ValueTask InvalidateTenantAsync(long? tenantId, CancellationToken cancellationToken);

    /// <summary>Drops everything, for changes whose tenant scope is unknown, such as a renamed role.</summary>
    ValueTask InvalidateAllAsync(CancellationToken cancellationToken);
}
