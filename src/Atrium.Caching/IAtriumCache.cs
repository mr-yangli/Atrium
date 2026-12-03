namespace Atrium.Caching;

/// <summary>A cached value, allowing <see langword="null"/> and default values to be stored.</summary>
/// <param name="Value">The cached value.</param>
public sealed record AtriumCacheEntry<T>(T? Value);

/// <summary>
/// Provider-neutral cache used by framework modules for permission and tenant lookups.
/// </summary>
/// <remarks>
/// <para>
/// The database stays authoritative: a cache miss or an unavailable provider must not be answered
/// with a fabricated default. <see cref="GetAsync{T}"/> therefore returns <see langword="null"/> only
/// for a miss, while a stored <see langword="null"/> is returned as an entry.
/// </para>
/// <para>
/// Keys must be bounded. Include the tenant and subject identifiers that scope the value, and avoid
/// unbounded high-cardinality segments such as request identifiers.
/// </para>
/// </remarks>
public interface IAtriumCache
{
    /// <summary>Gets a cached entry, or <see langword="null"/> when nothing is cached for the key.</summary>
    ValueTask<AtriumCacheEntry<T>?> GetAsync<T>(string key, CancellationToken cancellationToken = default);

    /// <summary>Caches a value for the given lifetime.</summary>
    ValueTask SetAsync<T>(string key, T? value, TimeSpan ttl, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the cached entry, or produces and caches one. Concurrent callers for the same key share
    /// a single factory invocation.
    /// </summary>
    ValueTask<AtriumCacheEntry<T>> GetOrAddAsync<T>(
        string key,
        Func<CancellationToken, ValueTask<T?>> factory,
        TimeSpan ttl,
        CancellationToken cancellationToken = default);

    /// <summary>Removes one key.</summary>
    ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Removes every key that starts with the given prefix.</summary>
    /// <remarks>
    /// Used by invalidation paths such as "all permission entries for one role". The prefix must not be
    /// empty; use <see cref="ClearAsync"/> when dropping the whole cache is intended.
    /// </remarks>
    ValueTask RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes keys matching a glob pattern, where <c>*</c> matches any run of characters.
    /// </summary>
    /// <remarks>
    /// This is what makes invalidation correct when the cache is shared: an entry scoped by two segments
    /// (tenant and subject) can be dropped by either dimension without enumerating keys in the caller.
    /// Providers implement it by server-side pattern matching, so an invalidation is not bounded by what
    /// one process happens to know.
    /// </remarks>
    ValueTask RemoveByPatternAsync(string pattern, CancellationToken cancellationToken = default);

    /// <summary>Removes every cached entry.</summary>
    ValueTask ClearAsync(CancellationToken cancellationToken = default);
}
