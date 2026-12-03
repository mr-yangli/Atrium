using System.Globalization;
using Microsoft.Extensions.Options;
using Atrium.Caching;
using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <inheritdoc />
public sealed class AtriumPermissionCache(
    IAtriumCache cache,
    IOptions<AtriumAuthorizationOptions> options) : IAtriumPermissionCache, IAtriumPermissionCacheInvalidator
{
    const string Area = "authz";
    const string Name = "grants";

    public async ValueTask<HashSet<string>?> GetAsync(
        long? tenantId,
        string? userId,
        CancellationToken cancellationToken)
    {
        var entry = await cache.GetAsync<HashSet<string>>(BuildKey(tenantId, userId), cancellationToken)
            .ConfigureAwait(false);
        return entry?.Value;
    }

    public async ValueTask SetAsync(
        long? tenantId,
        string? userId,
        HashSet<string> permissionNames,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(permissionNames);
        await cache.SetAsync(
            BuildKey(tenantId, userId),
            permissionNames,
            options.Value.CacheDuration,
            cancellationToken).ConfigureAwait(false);
    }

    public ValueTask InvalidateUserAsync(string userId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        // One pattern drops the subject across every tenant, and a shared provider propagates the drop
        // to the other instances instead of waiting out the cache lifetime.
        return cache.RemoveByPatternAsync(
            AtriumCacheKey.Build(Area, Name, "*", UserSegment(userId)),
            cancellationToken);
    }

    public ValueTask InvalidateTenantAsync(long? tenantId, CancellationToken cancellationToken)
        => cache.RemoveByPatternAsync(
            AtriumCacheKey.Build(Area, Name, TenantSegment(tenantId), "*"),
            cancellationToken);

    public ValueTask InvalidateAllAsync(CancellationToken cancellationToken) => cache.ClearAsync(cancellationToken);

    static string TenantSegment(long? tenantId)
        => "t" + (tenantId ?? 0).ToString(CultureInfo.InvariantCulture);

    static string UserSegment(string userId) => "u" + userId;

    string BuildKey(long? tenantId, string? userId)
        => AtriumCacheKey.Build(
            Area,
            Name,
            // Both dimensions are in the key so either one can be invalidated by pattern alone.
            TenantSegment(tenantId),
            UserSegment(userId ?? "anonymous"));
}
