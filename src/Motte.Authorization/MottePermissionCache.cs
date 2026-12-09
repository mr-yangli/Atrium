using System.Globalization;
using Microsoft.Extensions.Options;
using Motte.Caching;

namespace Motte.Authorization;

/// <inheritdoc />
public sealed class MottePermissionCache(
    IMotteCache cache,
    IOptions<MotteAuthorizationOptions> options) : IMottePermissionCache, IMottePermissionCacheInvalidator
{
    const string Area = "authz";
    const string Name = "grants";
    const string Epoch = "epoch";
    const string Generation = "gen";
    const string EpochField = "v";

    /// <inheritdoc />
    public async ValueTask<long> GetStateAsync(long? tenantId, string? userId, CancellationToken cancellationToken)
    {
        var epoch = await GetEpochAsync(tenantId, cancellationToken).ConfigureAwait(false);
        var generation = await GetGenerationAsync(userId, cancellationToken).ConfigureAwait(false);
        return Combine(epoch, generation);
    }

    /// <summary>
    /// Both invalidation counters in the one segment a key carries. Folding costs nothing at read time that
    /// two segments would not: the checker already reads the tenant epoch per decision, and now reads the
    /// subject's generation beside it. Each counter would have to pass 4 billion revocations before an old
    /// state could be re-created — a wrap nobody reaches, and one the fold buys with a shorter key rather
    /// than with a wider one.
    /// </summary>
    static long Combine(long epoch, long generation) => unchecked((epoch << 32) | (uint)generation);

    async ValueTask<long> GetGenerationAsync(string? userId, CancellationToken cancellationToken)
    {
        // An anonymous decision has no subject generation to consult: InvalidateUserAsync requires an
        // identifier, so there is no sweep that could strand that key.
        if (string.IsNullOrEmpty(userId))
        {
            return 0L;
        }

        var stored = await cache.HashGetAsync(GenerationKey(userId), EpochField, cancellationToken)
            .ConfigureAwait(false);
        return long.TryParse(stored, NumberStyles.Integer, CultureInfo.InvariantCulture, out var generation)
            ? generation
            : 0L;
    }

    static string GenerationKey(string userId) => MotteCacheKey.Build(Area, Generation, UserSegment(userId));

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
        long state,
        CancellationToken cancellationToken)
    {
        var entry = await cache.GetAsync<HashSet<string>>(
            BuildKey(tenantId, userId, state),
            cancellationToken).ConfigureAwait(false);
        return entry?.Value;
    }

    /// <inheritdoc />
    public ValueTask SetAsync(
        long? tenantId,
        string? userId,
        long state,
        HashSet<string> permissionNames,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(permissionNames);
        return cache.SetAsync(
            BuildKey(tenantId, userId, state),
            permissionNames,
            options.Value.CacheDuration,
            cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Counted first, then deleted: a decision still being computed for this subject writes under the state
    /// token it read, so raising the generation before the sweep leaves that late answer unreachable while
    /// the pattern keeps memory bounded. The in-process counter moves with the bump, so a checker answering
    /// from what it remembered in this scope resolves again even while the removal is still on its way.
    /// </remarks>
    public async ValueTask InvalidateUserAsync(string userId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        MottePermissionInvalidation.Invalidate();

        // The subject's own generation, not the ambient tenant's epoch. Every key for this subject consults
        // that counter whichever tenant wrote it, so a caller acting from a host scope or from inside a
        // cross-tenant session retires the entries it actually means to. Bumping the ambient epoch instead
        // would invalidate every subject in that one tenant and still leave other tenants' in-flight
        // computations free to write a stale answer back.
        await cache.HashIncrementAsync(GenerationKey(userId), EpochField, 1, cancellationToken)
            .ConfigureAwait(false);
        await cache.RemoveByPatternAsync(
            MotteCacheKey.Build(Area, Name, "*", "*", UserSegment(EscapeGlob(userId))),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Neutralizes glob metacharacters in a value that is data, not a pattern. <c>RemoveByPatternAsync</c>
    /// takes the caller's glob verbatim — that is how the <c>*</c> segments above work — so a subject
    /// identifier containing <c>*</c> or <c>?</c> would otherwise widen this deletion across other
    /// subjects' entries. Keys are built without this escape, so the backslashes are what matches them.
    /// </summary>
    static string EscapeGlob(string value)
    {
        if (value.IndexOfAny(['*', '?', '[', ']', '\\']) < 0)
        {
            return value;
        }

        var builder = new System.Text.StringBuilder(value.Length + 4);
        foreach (var character in value)
        {
            if (character is '*' or '?' or '[' or ']' or '\\')
            {
                builder.Append('\\');
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    /// <inheritdoc />
    public async ValueTask InvalidateTenantAsync(long? tenantId, CancellationToken cancellationToken)
    {
        MottePermissionInvalidation.Invalidate();
        await BumpAsync(tenantId, cancellationToken).ConfigureAwait(false);
        await cache.RemoveByPatternAsync(
            MotteCacheKey.Build(Area, Name, "*", TenantSegment(tenantId), "*"),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask InvalidateAllAsync(CancellationToken cancellationToken)
    {
        MottePermissionInvalidation.Invalidate();
        return cache.ClearAsync(cancellationToken);
    }

    async ValueTask BumpAsync(long? tenantId, CancellationToken cancellationToken)
        => await cache.HashIncrementAsync(EpochKey(tenantId), EpochField, 1, cancellationToken).ConfigureAwait(false);

    static string EpochKey(long? tenantId) => MotteCacheKey.Build(Area, Epoch, TenantSegment(tenantId));

    static string BuildKey(long? tenantId, string? userId, long state)
        => MotteCacheKey.Build(Area, Name, StateSegment(state), TenantSegment(tenantId), UserSegmentOrNull(userId));

    // The segment keeps its historical "e" prefix; the number in it is now the folded pair, which is a
    // different value space, not a different key shape.
    static string StateSegment(long state) => "e" + state.ToString(CultureInfo.InvariantCulture);

    static string TenantSegment(long? tenantId)
        => "t" + (tenantId ?? 0).ToString(CultureInfo.InvariantCulture);

    static string UserSegment(string userId) => "u" + userId;

    static string? UserSegmentOrNull(string? userId) => userId is null ? null : UserSegment(userId);
}
