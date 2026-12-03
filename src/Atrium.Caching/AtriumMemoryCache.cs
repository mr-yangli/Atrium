using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Atrium.Caching;

/// <summary>
/// In-process cache with explicit lifetime, a bounded entry count, and single-flight reads.
/// </summary>
/// <remarks>
/// <para>
/// This implementation is per process. It does not synchronize entries or invalidation across instances;
/// a multi-node deployment needs a shared provider or a cache design that tolerates node-local staleness.
/// </para>
/// <para>
/// Values are handed out by reference, so callers must not mutate a value read from the cache. Entries
/// hold strong references until they expire or are evicted, so cached graphs must stay small.
/// </para>
/// </remarks>
public sealed class AtriumMemoryCache : IAtriumCache
{
    /// <summary>Boxes a <see cref="AtriumCacheEntry{T}"/> with its absolute expiry in UTC ticks.</summary>
    sealed class CacheEntry(object value, long expiresAtUtcTicks)
    {
        public object Value { get; } = value;

        public long ExpiresAtUtcTicks { get; } = expiresAtUtcTicks;
    }

    readonly ConcurrentDictionary<string, CacheEntry> _entries = new(StringComparer.Ordinal);

    readonly AtriumCacheSingleFlight _singleFlight = new();

    readonly TimeProvider _timeProvider;
    readonly int _sizeLimit;
    readonly long _sweepIntervalTicks;

    long _nextSweepUtcTicks;

    public AtriumMemoryCache(TimeProvider timeProvider, AtriumCachingOptions options)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _timeProvider = timeProvider;
        _sizeLimit = options.SizeLimit;
        _sweepIntervalTicks = options.SweepInterval.Ticks;
        _nextSweepUtcTicks = timeProvider.GetUtcNow().UtcTicks;
    }

    public ValueTask<AtriumCacheEntry<T>?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        cancellationToken.ThrowIfCancellationRequested();

        if (!_entries.TryGetValue(key, out var entry)
            || !TryRead<T>(key, entry, out var value))
        {
            return ValueTask.FromResult<AtriumCacheEntry<T>?>(null);
        }

        return ValueTask.FromResult<AtriumCacheEntry<T>?>(value);
    }

    public ValueTask SetAsync<T>(string key, T? value, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        ValidateTtl(ttl);
        cancellationToken.ThrowIfCancellationRequested();

        Store(key, new AtriumCacheEntry<T>(value), ttl);
        return ValueTask.CompletedTask;
    }

    public async ValueTask<AtriumCacheEntry<T>> GetOrAddAsync<T>(
        string key,
        Func<CancellationToken, ValueTask<T?>> factory,
        TimeSpan ttl,
        CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        ArgumentNullException.ThrowIfNull(factory);
        ValidateTtl(ttl);

        var cached = await GetAsync<T>(key, cancellationToken).ConfigureAwait(false);
        if (cached is not null)
        {
            return cached;
        }

        var entry = await _singleFlight.RunAsync(
            $"{typeof(T).FullName}.{key}",
            async token =>
            {
                var value = await factory(token).ConfigureAwait(false);
                var produced = new AtriumCacheEntry<T>(value);
                Store(key, produced, ttl);
                return produced;
            },
            cancellationToken).ConfigureAwait(false);

        return entry;
    }

    public ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        cancellationToken.ThrowIfCancellationRequested();

        _entries.TryRemove(key, out _);
        return ValueTask.CompletedTask;
    }

    public ValueTask RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var pair in _entries.ToArray())
        {
            if (pair.Key.StartsWith(prefix, StringComparison.Ordinal))
            {
                // The value-aware overload avoids dropping an entry another thread just refreshed.
                _entries.TryRemove(pair);
            }
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask RemoveByPatternAsync(string pattern, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        cancellationToken.ThrowIfCancellationRequested();

        if (!pattern.Contains('*'))
        {
            _entries.TryRemove(pattern, out _);
            return ValueTask.CompletedTask;
        }

        foreach (var key in _entries.Keys.ToArray())
        {
            if (Matches(key, pattern))
            {
                _entries.TryRemove(key, out _);
            }
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask ClearAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _entries.Clear();
        return ValueTask.CompletedTask;
    }

    bool TryRead<T>(string key, CacheEntry entry, [NotNullWhen(true)] out AtriumCacheEntry<T>? value)
    {
        if (entry.Value is not AtriumCacheEntry<T> typed)
        {
            // Another typed writer replaced this key; report a miss instead of casting blindly.
            value = null;
            return false;
        }

        if (entry.ExpiresAtUtcTicks <= _timeProvider.GetUtcNow().UtcTicks)
        {
            _entries.TryRemove(new KeyValuePair<string, CacheEntry>(key, entry));
            value = null;
            return false;
        }

        value = typed;
        return true;
    }

    void Store<T>(string key, AtriumCacheEntry<T> entry, TimeSpan ttl)
    {
        var stored = new CacheEntry(entry, _timeProvider.GetUtcNow().UtcTicks + ttl.Ticks);
        _entries.AddOrUpdate(key, stored, (_, _) => stored);
        SweepAndTrim();
    }

    void SweepAndTrim()
    {
        var nowTicks = _timeProvider.GetUtcNow().UtcTicks;

        // Reads expire entries lazily; the throttled sweep keeps memory reclaimed when writes are rare.
        var due = Interlocked.Read(ref _nextSweepUtcTicks);
        if (nowTicks >= due
            && Interlocked.CompareExchange(ref _nextSweepUtcTicks, nowTicks + _sweepIntervalTicks, due) == due)
        {
            RemoveExpired(nowTicks);
        }

        if (_entries.Count > _sizeLimit)
        {
            TrimToSizeLimit(nowTicks);
        }
    }

    void RemoveExpired(long nowTicks)
    {
        foreach (var pair in _entries)
        {
            if (pair.Value.ExpiresAtUtcTicks <= nowTicks)
            {
                _entries.TryRemove(pair);
            }
        }
    }

    void TrimToSizeLimit(long nowTicks)
    {
        RemoveExpired(nowTicks);

        var overflow = _entries.Count - _sizeLimit;
        if (overflow <= 0)
        {
            return;
        }

        // Dropping the soonest-expiring entries keeps the keys that are still worth their slot.
        foreach (var pair in _entries
                     .OrderBy(static candidate => candidate.Value.ExpiresAtUtcTicks)
                     .Take(overflow)
                     .ToArray())
        {
            _entries.TryRemove(pair);
        }
    }

    static void ThrowIfInvalidKey(string key) => ArgumentException.ThrowIfNullOrWhiteSpace(key);

    /// <summary>
    /// Glob match where <c>*</c> stands for any run of characters. Written as a scan rather than a regex
    /// so an untrusted pattern cannot cost more than its literal length.
    /// </summary>
    static bool Matches(string value, string pattern)
    {
        var segments = pattern.Split('*');
        if (segments.Length == 1)
        {
            return string.Equals(value, pattern, StringComparison.Ordinal);
        }

        var literalLength = 0;
        foreach (var segment in segments)
        {
            literalLength += segment.Length;
        }

        if (literalLength > value.Length)
        {
            return false;
        }

        if (!value.StartsWith(segments[0], StringComparison.Ordinal)
            || !value.EndsWith(segments[^1], StringComparison.Ordinal))
        {
            return false;
        }

        var cursor = segments[0].Length;
        var searchable = value.Length - cursor - segments[^1].Length;
        if (searchable < 0)
        {
            return false;
        }

        for (var index = 1; index < segments.Length - 1; index++)
        {
            if (segments[index].Length == 0)
            {
                continue;
            }

            var found = value.IndexOf(segments[index], cursor, searchable, StringComparison.Ordinal);
            if (found < 0)
            {
                return false;
            }

            var consumed = found + segments[index].Length - cursor;
            cursor += consumed;
            searchable -= consumed;
        }

        return true;
    }

    static void ValidateTtl(TimeSpan ttl)
    {
        if (ttl <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(ttl), null, "The cache lifetime must be positive.");
        }
    }
}
