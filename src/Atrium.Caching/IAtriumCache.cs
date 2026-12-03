namespace Atrium.Caching;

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

    /// <summary>Whether a key exists. Distinguishes "expired" from "never written".</summary>
    ValueTask<bool> KeyExistsAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Applies a new lifetime to an existing key, returning false when the key is absent.</summary>
    ValueTask<bool> ExpireAsync(string key, TimeSpan ttl, CancellationToken cancellationToken = default);

    /// <summary>
    /// Remaining lifetime, <see cref="TimeSpan.Zero"/> for a key that never expires, and null when it is gone.
    /// </summary>
    ValueTask<TimeSpan?> TtlAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds to a counter stored at the key, returning the new value. A missing key starts at zero.
    /// </summary>
    /// <remarks>
    /// Counters are the one place where the cache is authoritative for a short window (rate limits, retry
    /// budgets). Anything that must survive eviction belongs in the database.
    /// </remarks>
    ValueTask<long> IncrementAsync(string key, long delta = 1, CancellationToken cancellationToken = default);

    /// <summary>Writes one field of a hash entry.</summary>
    ValueTask HashSetAsync(string key, string field, string value, CancellationToken cancellationToken = default);

    /// <summary>Writes several fields of a hash entry in one round trip.</summary>
    ValueTask HashSetAsync(string key, IReadOnlyDictionary<string, string> fields, CancellationToken cancellationToken = default);

    /// <summary>Reads one hash field, or null when the key or field is absent.</summary>
    ValueTask<string?> HashGetAsync(string key, string field, CancellationToken cancellationToken = default);

    /// <summary>Reads a whole hash. Empty when the key is absent.</summary>
    ValueTask<IReadOnlyDictionary<string, string>> HashGetAllAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Removes hash fields, returning how many were present.</summary>
    ValueTask<long> HashDeleteAsync(string key, IReadOnlyList<string> fields, CancellationToken cancellationToken = default);

    /// <summary>Whether a hash field exists.</summary>
    ValueTask<bool> HashExistsAsync(string key, string field, CancellationToken cancellationToken = default);

    /// <summary>Adds to a hash field used as a counter, returning the new value.</summary>
    ValueTask<long> HashIncrementAsync(string key, string field, long delta, CancellationToken cancellationToken = default);

    /// <summary>Adds members to a set, returning how many were new.</summary>
    ValueTask<long> SetAddAsync(string key, IReadOnlyList<string> members, CancellationToken cancellationToken = default);

    /// <summary>Lists a set. Empty when the key is absent.</summary>
    ValueTask<IReadOnlyList<string>> SetMembersAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Removes set members, returning how many were present.</summary>
    ValueTask<long> SetRemoveAsync(string key, IReadOnlyList<string> members, CancellationToken cancellationToken = default);

    /// <summary>Whether a member belongs to the set.</summary>
    ValueTask<bool> SetContainsAsync(string key, string member, CancellationToken cancellationToken = default);

    /// <summary>Adds or updates sorted set members by score, returning how many were new.</summary>
    ValueTask<long> SortedSetAddAsync(string key, IReadOnlyDictionary<string, double> members, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads a sorted range by rank. <paramref name="start"/> and <paramref name="stop"/> are inclusive and
    /// may be negative to count from the end, which is how the top N is read without knowing the size.
    /// </summary>
    ValueTask<IReadOnlyList<string>> SortedSetRangeAsync(
        string key,
        long start,
        long stop,
        CancellationToken cancellationToken = default);

    /// <summary>Reads one member's score, or null when the key or member is absent.</summary>
    ValueTask<double?> SortedSetScoreAsync(string key, string member, CancellationToken cancellationToken = default);
}
