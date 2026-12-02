using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Spark.Caching;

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
public sealed class SparkMemoryCache : ISparkCache
{
    /// <summary>Boxes a <see cref="SparkCacheEntry{T}"/> with its absolute expiry in UTC ticks.</summary>
    sealed class CacheEntry(object value, long expiresAtUtcTicks)
    {
        public object Value { get; } = value;

        public long ExpiresAtUtcTicks { get; } = expiresAtUtcTicks;
    }

    readonly ConcurrentDictionary<string, CacheEntry> _entries = new(StringComparer.Ordinal);

    /// <summary>In-flight producers, keyed by value type and cache key, so concurrent misses run one factory.</summary>
    readonly ConcurrentDictionary<string, Task> _producers = new(StringComparer.Ordinal);

    readonly TimeProvider _timeProvider;
    readonly int _sizeLimit;
    readonly long _sweepIntervalTicks;

    long _nextSweepUtcTicks;

    public SparkMemoryCache(TimeProvider timeProvider, SparkCachingOptions options)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _timeProvider = timeProvider;
        _sizeLimit = options.SizeLimit;
        _sweepIntervalTicks = options.SweepInterval.Ticks;
        _nextSweepUtcTicks = timeProvider.GetUtcNow().UtcTicks;
    }

    public ValueTask<SparkCacheEntry<T>?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        cancellationToken.ThrowIfCancellationRequested();

        if (!_entries.TryGetValue(key, out var entry)
            || !TryRead<T>(key, entry, out var value))
        {
            return ValueTask.FromResult<SparkCacheEntry<T>?>(null);
        }

        return ValueTask.FromResult<SparkCacheEntry<T>?>(value);
    }

    public ValueTask SetAsync<T>(string key, T? value, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        ValidateTtl(ttl);
        cancellationToken.ThrowIfCancellationRequested();

        Store(key, new SparkCacheEntry<T>(value), ttl);
        return ValueTask.CompletedTask;
    }

    public async ValueTask<SparkCacheEntry<T>> GetOrAddAsync<T>(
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

        // The type is part of the producer key because one key shape may hold different CLR types.
        var producerKey = $"{typeof(T).FullName}.{key}";
        var producer = new TaskCompletionSource<SparkCacheEntry<T>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = _producers.GetOrAdd(producerKey, producer.Task);
        if (!ReferenceEquals(current, producer.Task))
        {
            return await ((Task<SparkCacheEntry<T>>)current).WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var value = await factory(cancellationToken).ConfigureAwait(false);
            var entry = new SparkCacheEntry<T>(value);
            Store(key, entry, ttl);
            producer.SetResult(entry);
            return entry;
        }
        catch (Exception exception)
        {
            // A failed factory caches nothing, and concurrent waiters observe the same failure.
            producer.SetException(exception);
            throw;
        }
        finally
        {
            _producers.TryRemove(new KeyValuePair<string, Task>(producerKey, producer.Task));
        }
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

    public ValueTask ClearAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _entries.Clear();
        return ValueTask.CompletedTask;
    }

    bool TryRead<T>(string key, CacheEntry entry, [NotNullWhen(true)] out SparkCacheEntry<T>? value)
    {
        if (entry.Value is not SparkCacheEntry<T> typed)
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

    void Store<T>(string key, SparkCacheEntry<T> entry, TimeSpan ttl)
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

    static void ValidateTtl(TimeSpan ttl)
    {
        if (ttl <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(ttl), null, "The cache lifetime must be positive.");
        }
    }
}
