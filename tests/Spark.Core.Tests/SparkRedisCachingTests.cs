using Microsoft.Extensions.Options;
using QuickRedis;
using Spark.Authorization;
using Spark.Caching;
using Spark.Caching.QuickRedis;
using Xunit;

namespace Spark.Core.Tests;

/// <summary>
/// Exercises the shared cache provider against a real Redis target, because the point of this provider is
/// that invalidation crosses process boundaries — something a mock cannot show.
/// </summary>
/// <remarks>
/// Uses database 13 by default and only ever removes keys under its own prefix, so a shared developer
/// instance keeps its other data. Override with <c>SPARK_REDIS_CONNECTION</c>.
/// </remarks>
public sealed class SparkRedisCachingTests
{
    const string Prefix = "spark:test:cache:";

    [RedisFact]
    public async Task SetGetRoundtrip_DistinguishesCachedNullFromMiss()
    {
        var (redis, cache) = await CreateCacheAsync();
        await using var _ = redis;

        await cache.SetAsync<string?>("user:42", null, TimeSpan.FromMinutes(1));
        var entry = await cache.GetAsync<string>("user:42");

        Assert.NotNull(entry);
        Assert.Null(entry.Value);
        Assert.Null(await cache.GetAsync<string>("user:43"));

        await cache.SetAsync("user:44", "Ada", TimeSpan.FromMinutes(1));
        Assert.Equal("Ada", (await cache.GetAsync<string>("user:44"))!.Value);
    }

    [RedisFact]
    public async Task EntriesExpireOnTheServer()
    {
        var (redis, cache) = await CreateCacheAsync();
        await using var _ = redis;

        await cache.SetAsync("short", "value", TimeSpan.FromSeconds(1));
        Assert.NotNull(await cache.GetAsync<string>("short"));

        await Task.Delay(1_400);
        Assert.Null(await cache.GetAsync<string>("short"));
    }

    [RedisFact]
    public async Task GetOrAddStoresOnceAndSharesTheProducedValue()
    {
        var (redis, cache) = await CreateCacheAsync();
        await using var _ = redis;
        var calls = 0;

        var entries = await Task.WhenAll(
            Task.Run(() => ProduceAsync(cache)),
            Task.Run(() => ProduceAsync(cache)));

        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.All(entries, entry => Assert.Equal("produced", entry!.Value));

        async Task<SparkCacheEntry<string>?> ProduceAsync(ISparkCache target)
            => await target.GetOrAddAsync(
                "cold:key",
                _ =>
                {
                    Interlocked.Increment(ref calls);
                    return ValueTask.FromResult<string?>("produced");
                },
                TimeSpan.FromMinutes(1));
    }

    [RedisFact]
    public async Task RemovalStaysInsideTheConfiguredPrefix()
    {
        var (redis, cache) = await CreateCacheAsync();
        await using var _ = redis;
        await cache.SetAsync("perm:tenant:1:user:7", "read", TimeSpan.FromMinutes(5));
        await cache.SetAsync("perm:tenant:2:user:7", "read", TimeSpan.FromMinutes(5));

        // Someone else's key in the same database must survive our clearing.
        await redis.SetAsync("other:team:key", "keep", TimeSpan.FromMinutes(5));

        await cache.RemoveByPatternAsync("perm:tenant:1:*");
        Assert.Null(await cache.GetAsync<string>("perm:tenant:1:user:7"));
        Assert.NotNull(await cache.GetAsync<string>("perm:tenant:2:user:7"));

        await cache.ClearAsync();
        Assert.Null(await cache.GetAsync<string>("perm:tenant:2:user:7"));
        Assert.Equal("keep", (await redis.GetAsync("other:team:key")).ToString());
        await redis.DelAsync("other:team:key");
    }

    [RedisFact]
    public async Task InvalidationReachesAnotherInstance()
    {
        // Two independent clients stand in for two application nodes sharing one Redis.
        var (firstRedis, firstCache) = await CreateCacheAsync();
        var (secondRedis, secondCache) = await CreateCacheAsync();
        await using var cleanup = firstRedis;
        await using var _ = secondRedis;

        var firstPermission = new SparkPermissionCache(firstCache, MicrosoftOptions(TimeSpan.FromMinutes(5)));
        var secondPermission = new SparkPermissionCache(secondCache, MicrosoftOptions(TimeSpan.FromMinutes(5)));
        var granted = new HashSet<string>(StringComparer.Ordinal) { "Docs.Write" };

        await firstPermission.SetAsync(tenantId: 1, userId: "user-7", granted, CancellationToken.None);

        Assert.Equal(granted, await secondPermission.GetAsync(1, "user-7", CancellationToken.None));

        await secondPermission.InvalidateTenantAsync(1, CancellationToken.None);

        // The node that cached the decision must not keep serving it after another node revoked it.
        Assert.Null(await firstPermission.GetAsync(1, "user-7", CancellationToken.None));
    }

    static Microsoft.Extensions.Options.IOptions<SparkAuthorizationOptions> MicrosoftOptions(TimeSpan ttl)
        => new OptionsWrapper<SparkAuthorizationOptions>(new SparkAuthorizationOptions { CacheDuration = ttl });

    static async Task<(IRedisClient Redis, ISparkCache Cache)> CreateCacheAsync()
    {
        var redis = QuickRedisClient.Standalone(RedisFactAttribute.ConnectionString);
        var options = new SparkRedisCachingOptions { KeyPrefix = Prefix, ScanPageSize = 50 };
        var cache = new QuickRedisSparkCache(redis, new OptionsWrapper<SparkRedisCachingOptions>(options));

        // Start from a clean namespace so a leftover key from an earlier run cannot satisfy an assertion.
        await cache.ClearAsync();
        return (redis, cache);
    }
}
