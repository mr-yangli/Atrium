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

    public QuickRedisAtriumCache(IRedisClient redis, IOptions<AtriumRedisCachingOptions> options)
    {
        ArgumentNullException.ThrowIfNull(redis);
        ArgumentNullException.ThrowIfNull(options);
        options.Value.Validate();

        _redis = redis;
        _prefix = options.Value.KeyPrefix;
        _scanPageSize = options.Value.ScanPageSize;
    }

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

    public ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        ThrowIfInvalidKey(key);
        return InvokeAsync(_redis.DelAsync(_prefix + key), cancellationToken);
    }

    public ValueTask RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        return RemoveByPatternAsync(prefix + "*", cancellationToken);
    }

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
    public ValueTask ClearAsync(CancellationToken cancellationToken = default)
        => RemoveByPatternAsync("*", cancellationToken);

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
        await InvokeAsync(_redis.DelAsync([.. keys]), cancellationToken).ConfigureAwait(false);
    }

    static async ValueTask InvokeAsync(ValueTask<long> operation, CancellationToken cancellationToken)
    {
        _ = await operation.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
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
