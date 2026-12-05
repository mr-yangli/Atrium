using System.Globalization;
using Microsoft.Extensions.Options;
using Atrium.Caching;
using Atrium.MultiTenancy;

namespace Atrium.Authorization;

/// <inheritdoc />
public sealed class AtriumPermissionCache(
    IAtriumCache cache,
    IOptions<AtriumAuthorizationOptions> options,
    ICurrentTenant? currentTenant = null) : IAtriumPermissionCache, IAtriumPermissionCacheInvalidator
{
    const string Area = "authz";
    const string Name = "grants";
    const string Epoch = "epoch";
    const string EpochField = "v";

    /// <inheritdoc />
    public async ValueTask<long> GetEpochAsync(long? tenantId, CancellationToken cancellationToken)
    {
        // A hash field rather than a plain counter: the cache contract stores typed values as an envelope,
        // while a counter written by INCR is a bare number, and reading one through the other path would
        // fail on a shared provider. HINCRBY is atomic and reads back as text on every provider.
        var stored = await cache.HashGetAsync(EpochKey(tenantId), EpochField, cancellationToken).ConfigureAwait(false);
        return long.TryParse(stored, NumberStyles.Integer, CultureInfo.InvariantCulture, out var epoch) ? epoch : 0L;
    }

    /// <inheritdoc />
    public async ValueTask<HashSet<string>?> GetAsync(
        long? tenantId,
        string? userId,
        long epoch,
        CancellationToken cancellationToken)
    {
        var entry = await cache.GetAsync<HashSet<string>>(
            BuildKey(tenantId, userId, epoch),
            cancellationToken).ConfigureAwait(false);
        return entry?.Value;
    }

    /// <inheritdoc />
    public ValueTask SetAsync(
        long? tenantId,
        string? userId,
        long epoch,
        HashSet<string> permissionNames,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(permissionNames);
        return cache.SetAsync(
            BuildKey(tenantId, userId, epoch),
            permissionNames,
            options.Value.CacheDuration,
            cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The change is counted first, so a checker that answers from what it remembered resolves again even
    /// while the removal below is still on its way.
    /// </remarks>
    public async ValueTask InvalidateUserAsync(string userId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        AtriumPermissionInvalidation.Invalidate();

        // Bump first, then delete. A decision still being computed for this subject writes under the epoch
        // it read, so the bump leaves that late write unreachable while the pattern keeps memory bounded.
        await BumpAsync(currentTenant?.Id, cancellationToken).ConfigureAwait(false);
        await cache.RemoveByPatternAsync(
            AtriumCacheKey.Build(Area, Name, "*", "*", UserSegment(userId)),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask InvalidateTenantAsync(long? tenantId, CancellationToken cancellationToken)
    {
        AtriumPermissionInvalidation.Invalidate();
        await BumpAsync(tenantId, cancellationToken).ConfigureAwait(false);
        await cache.RemoveByPatternAsync(
            AtriumCacheKey.Build(Area, Name, "*", TenantSegment(tenantId), "*"),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask InvalidateAllAsync(CancellationToken cancellationToken)
    {
        AtriumPermissionInvalidation.Invalidate();
        return cache.ClearAsync(cancellationToken);
    }

    async ValueTask BumpAsync(long? tenantId, CancellationToken cancellationToken)
        => await cache.HashIncrementAsync(EpochKey(tenantId), EpochField, 1, cancellationToken).ConfigureAwait(false);

    static string EpochKey(long? tenantId) => AtriumCacheKey.Build(Area, Epoch, TenantSegment(tenantId));

    static string BuildKey(long? tenantId, string? userId, long epoch)
        => AtriumCacheKey.Build(Area, Name, EpochSegment(epoch), TenantSegment(tenantId), UserSegmentOrNull(userId));

    static string EpochSegment(long epoch) => "e" + epoch.ToString(CultureInfo.InvariantCulture);

    static string TenantSegment(long? tenantId)
        => "t" + (tenantId ?? 0).ToString(CultureInfo.InvariantCulture);

    static string UserSegment(string userId) => "u" + userId;

    static string? UserSegmentOrNull(string? userId) => userId is null ? null : UserSegment(userId);
}
