using System.Text.Json;
using Microsoft.Extensions.Options;
using QuickRedis;

namespace Atrium.Caching.QuickRedis;

/// <summary>
/// Shared cache backed by QuickRedis, so an invalidation reaches every instance at once.
/// </summary>
/// <remarks>
/// <para>
/// Values are stored as the JSON of <see cref="AtriumCacheEntry{T}"/> rather than the bare payload: a
/// cached <see langword="null"/> must stay distinguishable from a miss, which an absent key cannot express
/// on its own.
/// </para>
/// <para>
/// Keys are prefixed by <see cref="AtriumRedisCachingOptions.KeyPrefix"/>, and pattern removal is a server
/// side SCAN. Capacity and eviction are the server's concern (<c>maxmemory</c> plus policy), and
/// <see cref="ClearAsync"/> removes only this prefix rather than flushing the database.
/// </para>
/// <para>
/// Concurrent merging is process local, as it is for the in-memory provider: two cold nodes can both run
/// the factory. Cross-node request shedding would need a shared lock plus a rule for a holder that dies
/// mid-compute, which this provider does not pretend to offer.
/// </para>
/// </remarks>
public sealed class QuickRedisAtriumCache : IAtriumCache
{
    static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    readonly IRedisClient _redis;
    readonly AtriumCacheSingleFlight _singleFlight = new();
    readonly string _prefix;
    readonly int _scanPageSize;
    readonly bool _unlink;

    /// <summary>Creates a cache over one client, validating the namespace and scan options up front.</summary>
    public QuickRedisAtriumCache(IRedisClient redis, IOptions<AtriumRedisCachingOptions> options)
    {
        ArgumentNullException.ThrowIfNull(redis);
        ArgumentNullException.ThrowIfNull(options);
        options.Value.Validate();

        _redis = redis;
        _prefix = options.Value.ResolveKeyPrefix();
        _scanPageSize = options.Value.ScanPageSize;
        _unlink = options.Value.UseUnlink;
    }

    /// <inheritdoc />
    public async ValueTask<AtriumCacheEntry<T>?> GetAsync<T>(
        string key,
        CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        var payload = await _redis.GetAsync(_prefix + key, cancellationToken).ConfigureAwait(false);
        var text = (string?)payload;
        return text is null
            ? null
            : JsonSerializer.Deserialize<AtriumCacheEntry<T>>(text, JsonOptions);
    }

    /// <inheritdoc />
    public ValueTask SetAsync<T>(
        string key,
        T? value,
        TimeSpan ttl,
        CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        ValidateTtl(ttl);
        return SetEntryAsync(key, new AtriumCacheEntry<T>(value), ttl, cancellationToken);
    }

    /// <inheritdoc />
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

        return await _singleFlight.RunAsync(
            $"{typeof(T).FullName}.{key}",
            async token =>
            {
                var value = await factory(token).ConfigureAwait(false);
                var entry = new AtriumCacheEntry<T>(value);
                await SetEntryAsync(key, entry, ttl, token).ConfigureAwait(false);
                return entry;
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        return DeleteKeysAsync([_prefix + key], cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        // The caller means a literal prefix. Handing metacharacters through untouched would let a stored key
        // containing * or ? widen the deletion across the namespace.
        return RemoveByPatternAsync(EscapeGlob(prefix) + "*", cancellationToken);
    }

    static string EscapeGlob(string value)
    {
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
    public async ValueTask RemoveByPatternAsync(string pattern, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        cancellationToken.ThrowIfCancellationRequested();

        // SCAN is the server-side match; a caller supplied '*' is honored, so removal is not bounded by
        // what this process happens to have cached. The pattern is scoped to this provider's prefix, which
        // keeps a shared database's other users out of reach.
        var batch = new List<string>(_scanPageSize);
        await foreach (var key in _redis
                           .ScanKeysAsync(_prefix + pattern, _scanPageSize, null, cancellationToken)
                           .ConfigureAwait(false))
        {
            batch.Add(key);
            if (batch.Count >= _scanPageSize)
            {
                await DeleteAsync(batch, cancellationToken).ConfigureAwait(false);
                batch.Clear();
            }
        }

        if (batch.Count > 0)
        {
            await DeleteAsync(batch, cancellationToken).ConfigureAwait(false);
        }
    }

    // Patterns are prefixed inside RemoveByPatternAsync, so this clears this provider's namespace only.
    /// <inheritdoc />
    public ValueTask ClearAsync(CancellationToken cancellationToken = default)
        => RemoveByPatternAsync("*", cancellationToken);

    /// <inheritdoc />
    public ValueTask<bool> KeyExistsAsync(string key, CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        return _redis.ExistsAsync(_prefix + key, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<bool> ExpireAsync(string key, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        ValidateTtl(ttl);
        return _redis.ExpireAsync(_prefix + key, ttl, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<TimeSpan?> TtlAsync(string key, CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        var seconds = await _redis.TtlAsync(_prefix + key, cancellationToken).ConfigureAwait(false);
        // Redis answers -2 for a missing key and -1 for one that never expires; the contract says null and Zero.
        return seconds switch
        {
            < 0 => seconds == -1 ? TimeSpan.Zero : null,
            _ => TimeSpan.FromSeconds(seconds),
        };
    }

    /// <inheritdoc />
    public ValueTask<long> IncrementAsync(
        string key,
        long delta = 1,
        CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        return _redis.IncrByAsync(_prefix + key, delta, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask HashSetAsync(
        string key,
        string field,
        string value,
        CancellationToken cancellationToken = default)
    {
        ThrowArguments(key, field);
        await _redis.HSetAsync(_prefix + key, field, value, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask HashSetAsync(
        string key,
        IReadOnlyDictionary<string, string> fields,
        CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        ArgumentNullException.ThrowIfNull(fields);
        return fields.Count == 0 ? ValueTask.CompletedTask : _redis.HMSetAsync(_prefix + key, fields, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<string?> HashGetAsync(
        string key,
        string field,
        CancellationToken cancellationToken = default)
    {
        ThrowArguments(key, field);
        var value = await _redis.HGetAsync(_prefix + key, field, cancellationToken).ConfigureAwait(false);
        return value.ToNullableString();
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<string, string>> HashGetAllAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        var entries = await _redis.HGetAllAsync(_prefix + key, cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<string, string>(entries.Count, StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            result[entry.Key] = entry.Value.ToNullableString() ?? string.Empty;
        }

        return result;
    }

    /// <inheritdoc />
    public ValueTask<long> HashDeleteAsync(
        string key,
        IReadOnlyList<string> fields,
        CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        ArgumentNullException.ThrowIfNull(fields);
        return fields.Count == 0 ? ValueTask.FromResult(0L) : _redis.HDelAsync(_prefix + key, fields, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<bool> HashExistsAsync(
        string key,
        string field,
        CancellationToken cancellationToken = default)
    {
        ThrowArguments(key, field);
        return _redis.HExistsAsync(_prefix + key, field, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<long> HashIncrementAsync(
        string key,
        string field,
        long delta,
        CancellationToken cancellationToken = default)
    {
        ThrowArguments(key, field);
        return _redis.HIncrByAsync(_prefix + key, field, delta, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<long> SetAddAsync(
        string key,
        IReadOnlyList<string> members,
        CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        cancellationToken.ThrowIfCancellationRequested();
        return members.Count == 0
            ? ValueTask.FromResult(0L)
            : _redis.SAddAsync(_prefix + key, [.. members]);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<string>> SetMembersAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        return await TextsAsync(await _redis.SMembersAsync(_prefix + key, cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public ValueTask<long> SetRemoveAsync(
        string key,
        IReadOnlyList<string> members,
        CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        cancellationToken.ThrowIfCancellationRequested();
        return members.Count == 0
            ? ValueTask.FromResult(0L)
            : _redis.SRemAsync(_prefix + key, [.. members]);
    }

    /// <inheritdoc />
    public ValueTask<bool> SetContainsAsync(string key, string member, CancellationToken cancellationToken = default)
    {
        ThrowArguments(key, member);
        return _redis.SIsMemberAsync(_prefix + key, member, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<long> SortedSetAddAsync(
        string key,
        IReadOnlyDictionary<string, double> members,
        CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        ArgumentNullException.ThrowIfNull(members);
        if (members.Count == 0)
        {
            return ValueTask.FromResult(0L);
        }

        var pairs = new List<KeyValuePair<double, string>>(members.Count);
        foreach (var member in members)
        {
            pairs.Add(new KeyValuePair<double, string>(member.Value, member.Key));
        }

        return _redis.ZAddAsync(_prefix + key, pairs, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<string>> SortedSetRangeAsync(
        string key,
        long start,
        long stop,
        CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        return await TextsAsync(await _redis
            .ZRangeAsync(_prefix + key, start, stop, withScores: false, cancellationToken)
            .ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async ValueTask<double?> SortedSetScoreAsync(
        string key,
        string member,
        CancellationToken cancellationToken = default)
    {
        ThrowArguments(key, member);
        var value = await _redis.ZScoreAsync(_prefix + key, member, cancellationToken).ConfigureAwait(false);
        var text = value.ToNullableString();
        return text is not null && double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var score)
            ? score
            : null;
    }

    static void ThrowArguments(string key, string field)
    {
        ThrowIfInvalidKey(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
    }

    static async ValueTask<IReadOnlyList<string>> TextsAsync(RedisValue[] values)
    {
        var result = new string[values.Length];
        for (var index = 0; index < values.Length; index++)
        {
            result[index] = values[index].ToNullableString() ?? string.Empty;
        }

        await ValueTask.CompletedTask;
        return result;
    }

    async ValueTask SetEntryAsync<T>(
        string key,
        AtriumCacheEntry<T> entry,
        TimeSpan ttl,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(entry, JsonOptions);
        var written = await _redis.SetAsync(
            _prefix + key,
            payload,
            ttl,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!written)
        {
            throw new InvalidOperationException($"The cache entry for '{key}' was not stored.");
        }
    }

    async ValueTask DeleteAsync(List<string> keys, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (keys.Count == 0)
        {
            return;
        }

        // Keys are returned by SCAN already prefixed, so no prefix is added here.
        await DeleteKeysAsync([.. keys], cancellationToken).ConfigureAwait(false);
    }

    static async ValueTask InvokeAsync(ValueTask<long> operation, CancellationToken cancellationToken)
    {
        _ = await operation.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    async ValueTask DeleteKeysAsync(string[] keys, CancellationToken cancellationToken)
    {
        if (keys.Length == 0)
        {
            return;
        }

        if (!_unlink)
        {
            await _redis.DelAsync(keys, cancellationToken).ConfigureAwait(false);
            return;
        }

        try
        {
            // UNLINK frees memory outside the command loop, which matters for the large sets an
            // invalidation pattern can match. Cluster proxies sometimes refuse it.
            await _redis.UnlinkAsync(keys).ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            await _redis.DelAsync(keys, cancellationToken).ConfigureAwait(false);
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
