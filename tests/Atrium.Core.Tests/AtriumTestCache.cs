using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Atrium.Caching;
using Atrium.Conventions;

/// <summary>
/// Offline implementation of the cache contract, used by the test book because the framework ships no
/// provider of its own.
/// </summary>
/// <remarks>
/// <para>
/// It follows the documented semantics rather than the Redis provider's behaviour: a stored null is an
/// entry, expiry is checked on read, and pattern removal matches the whole key. Behaviour that only makes
/// sense on a shared server — SCAN based invalidation, cross-node visibility, counters surviving a restart —
/// is covered against the live target in <c>AtriumRedisCachingTests</c>.
/// </para>
/// <para>
/// The convention attribute is what gets it registered: the test assemblies are the scan root, so every
/// fixture built through <c>AddAtriumApplication</c> resolves a cache without a per-fixture line. A test that
/// wants the real provider registers it explicitly, which outranks the scan.
/// </para>
/// </remarks>
[AtriumRegisterServices(ServiceLifetime.Singleton, Services = [typeof(IAtriumCache)])]
public sealed class AtriumTestCache(TimeProvider? clock = null) : IAtriumCache
{
    readonly TimeProvider _clock = clock ?? TimeProvider.System;
    readonly AtriumCacheSingleFlight _singleFlight = new();
    readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    readonly Dictionary<string, Dictionary<string, string>> _hashes = new(StringComparer.Ordinal);
    readonly Dictionary<string, HashSet<string>> _sets = new(StringComparer.Ordinal);
    readonly Dictionary<string, Dictionary<string, double>> _sorted = new(StringComparer.Ordinal);
    int _serial;

    public IReadOnlyDictionary<string, string>? RawHash(string key)
        => _hashes.TryGetValue(key, out var fields) ? fields : null;

    public ValueTask<AtriumCacheEntry<T>?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(TryRead<T>(key));
    }

    public ValueTask SetAsync<T>(string key, T? value, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateTtl(ttl);
        _entries[key] = new Entry(Serialize(value), _clock.GetUtcNow().UtcDateTime + ttl, ++_serial, Tag<T>());
        return ValueTask.CompletedTask;
    }

    public async ValueTask<AtriumCacheEntry<T>> GetOrAddAsync<T>(
        string key,
        Func<CancellationToken, ValueTask<T?>> factory,
        TimeSpan ttl,
        CancellationToken cancellationToken = default)
    {
        var existing = TryRead<T>(key);
        if (existing is not null)
        {
            return existing;
        }

        ArgumentNullException.ThrowIfNull(factory);
        ValidateTtl(ttl);
        return await _singleFlight.RunAsync(
            $"{typeof(T).FullName}.{key}",
            async token =>
            {
                var value = await factory(token).ConfigureAwait(false);
                _entries[key] = new Entry(Serialize(value), _clock.GetUtcNow().UtcDateTime + ttl, ++_serial, Tag<T>());
                return new AtriumCacheEntry<T>(value);
            },
            cancellationToken).ConfigureAwait(false);
    }

    public ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        _entries.Remove(key);
        return ValueTask.CompletedTask;
    }

    public ValueTask RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        return RemoveByPatternAsync(prefix + "*", cancellationToken);
    }

    public ValueTask RemoveByPatternAsync(string pattern, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        var regex = new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$", RegexOptions.CultureInvariant);
        foreach (var key in _entries.Keys.Where(candidate => regex.IsMatch(candidate)).ToArray())
        {
            _entries.Remove(key);
        }

        foreach (var key in _hashes.Keys.Where(candidate => regex.IsMatch(candidate)).ToArray())
        {
            _hashes.Remove(key);
        }

        foreach (var key in _sets.Keys.Where(candidate => regex.IsMatch(candidate)).ToArray())
        {
            _sets.Remove(key);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask ClearAsync(CancellationToken cancellationToken = default)
    {
        _entries.Clear();
        _hashes.Clear();
        _sets.Clear();
        _sorted.Clear();
        return ValueTask.CompletedTask;
    }

    public ValueTask<bool> KeyExistsAsync(string key, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(IsLive(key));

    public ValueTask<bool> ExpireAsync(string key, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        ValidateTtl(ttl);
        if (!IsLive(key))
        {
            return ValueTask.FromResult(false);
        }

        _entries[key] = _entries[key] with { ExpiresAt = _clock.GetUtcNow().UtcDateTime + ttl };
        return ValueTask.FromResult(true);
    }

    public ValueTask<TimeSpan?> TtlAsync(string key, CancellationToken cancellationToken = default)
        => ValueTask.FromResult<TimeSpan?>(IsLive(key)
            ? _entries[key].ExpiresAt - _clock.GetUtcNow().UtcDateTime
            : null);

    public ValueTask<long> IncrementAsync(string key, long delta = 1, CancellationToken cancellationToken = default)
    {
        var current = TryRead<long>(key)?.Value;
        var next = (current ?? 0) + delta;
        _entries[key] = new Entry(Serialize(next), DateTime.MaxValue, ++_serial, Tag<long>());
        return ValueTask.FromResult(next);
    }

    public ValueTask HashSetAsync(string key, string field, string value, CancellationToken cancellationToken = default)
    {
        Bucket(_hashes, key)[field] = value;
        return ValueTask.CompletedTask;
    }

    public ValueTask HashSetAsync(
        string key,
        IReadOnlyDictionary<string, string> fields,
        CancellationToken cancellationToken = default)
    {
        var bucket = Bucket(_hashes, key);
        foreach (var field in fields)
        {
            bucket[field.Key] = field.Value;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<string?> HashGetAsync(string key, string field, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(_hashes.TryGetValue(key, out var fields) && fields.TryGetValue(field, out var value)
            ? value
            : null);

    public ValueTask<IReadOnlyDictionary<string, string>> HashGetAllAsync(
        string key,
        CancellationToken cancellationToken = default)
        => ValueTask.FromResult<IReadOnlyDictionary<string, string>>(
            _hashes.TryGetValue(key, out var fields) ? new Dictionary<string, string>(fields, StringComparer.Ordinal) : new());

    public ValueTask<long> HashDeleteAsync(
        string key,
        IReadOnlyList<string> fields,
        CancellationToken cancellationToken = default)
    {
        if (!_hashes.TryGetValue(key, out var bucket))
        {
            return ValueTask.FromResult(0L);
        }

        var removed = 0L;
        foreach (var field in fields)
        {
            if (bucket.Remove(field))
            {
                removed++;
            }
        }

        return ValueTask.FromResult(removed);
    }

    public ValueTask<bool> HashExistsAsync(string key, string field, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(_hashes.TryGetValue(key, out var fields) && fields.ContainsKey(field));

    public ValueTask<long> HashIncrementAsync(
        string key,
        string field,
        long delta,
        CancellationToken cancellationToken = default)
    {
        var bucket = Bucket(_hashes, key);
        var next = (bucket.TryGetValue(field, out var text) && long.TryParse(text, out var current) ? current : 0) + delta;
        bucket[field] = next.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return ValueTask.FromResult(next);
    }

    public ValueTask<long> SetAddAsync(
        string key,
        IReadOnlyList<string> members,
        CancellationToken cancellationToken = default)
    {
        var bucket = Bucket(_sets, key);
        var added = 0L;
        foreach (var member in members)
        {
            if (bucket.Add(member))
            {
                added++;
            }
        }

        return ValueTask.FromResult(added);
    }

    public ValueTask<IReadOnlyList<string>> SetMembersAsync(string key, CancellationToken cancellationToken = default)
        => ValueTask.FromResult<IReadOnlyList<string>>(
            _sets.TryGetValue(key, out var members) ? [.. members.Order(StringComparer.Ordinal)] : []);

    public ValueTask<long> SetRemoveAsync(
        string key,
        IReadOnlyList<string> members,
        CancellationToken cancellationToken = default)
    {
        if (!_sets.TryGetValue(key, out var bucket))
        {
            return ValueTask.FromResult(0L);
        }

        var removed = 0L;
        foreach (var member in members)
        {
            if (bucket.Remove(member))
            {
                removed++;
            }
        }

        return ValueTask.FromResult(removed);
    }

    public ValueTask<bool> SetContainsAsync(string key, string member, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(_sets.TryGetValue(key, out var members) && members.Contains(member));

    public ValueTask<long> SortedSetAddAsync(
        string key,
        IReadOnlyDictionary<string, double> members,
        CancellationToken cancellationToken = default)
    {
        var bucket = Bucket(_sorted, key);
        var added = 0L;
        foreach (var member in members)
        {
            if (!bucket.TryAdd(member.Key, member.Value))
            {
                bucket[member.Key] = member.Value;
            }
            else
            {
                added++;
            }
        }

        return ValueTask.FromResult(added);
    }

    public ValueTask<IReadOnlyList<string>> SortedSetRangeAsync(
        string key,
        long start,
        long stop,
        CancellationToken cancellationToken = default)
    {
        if (!_sorted.TryGetValue(key, out var bucket))
        {
            return ValueTask.FromResult<IReadOnlyList<string>>([]);
        }

        var ordered = bucket.OrderBy(static pair => pair.Value).ThenBy(static pair => pair.Key, StringComparer.Ordinal)
            .Select(static pair => pair.Key)
            .ToList();
        var from = start < 0 ? Math.Max(0, ordered.Count + (int)start) : Math.Min((int)start, ordered.Count);
        var to = stop < 0 ? ordered.Count + (int)stop : Math.Min((int)stop, ordered.Count - 1);
        return ValueTask.FromResult<IReadOnlyList<string>>(
            from > to ? [] : ordered.GetRange(from, to - from + 1));
    }

    public ValueTask<double?> SortedSetScoreAsync(string key, string member, CancellationToken cancellationToken = default)
        => ValueTask.FromResult<double?>(_sorted.TryGetValue(key, out var members) && members.TryGetValue(member, out var score)
            ? score
            : null);

    bool IsLive(string key)
        => _entries.TryGetValue(key, out var entry) && entry.ExpiresAt > _clock.GetUtcNow().UtcDateTime;

    AtriumCacheEntry<T>? TryRead<T>(string key)
    {
        if (!IsLive(key) || _entries[key].TypeTag != Tag<T>())
        {
            // A different CLR type under the same key is a miss, not a deserialization failure to swallow.
            return null;
        }

        return new AtriumCacheEntry<T>(Deserialize<T>(_entries[key].Payload));
    }

    static string Tag<T>() => typeof(T).FullName ?? typeof(T).Name;

    static void ValidateTtl(TimeSpan ttl)
    {
        if (ttl <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(ttl), null, "The cache lifetime must be positive.");
        }
    }

    static string? Serialize<T>(T? value)
        => value is null ? null : System.Text.Json.JsonSerializer.Serialize(value);

    static T? Deserialize<T>(string? payload)
        => payload is null ? default : System.Text.Json.JsonSerializer.Deserialize<T>(payload);

    static TBucket Bucket<TBucket>(Dictionary<string, TBucket> map, string key)
        where TBucket : new()
    {
        if (!map.TryGetValue(key, out var bucket))
        {
            bucket = new TBucket();
            map[key] = bucket;
        }

        return bucket;
    }

    sealed record Entry(string? Payload, DateTime ExpiresAt, int Serial, string TypeTag);
}
