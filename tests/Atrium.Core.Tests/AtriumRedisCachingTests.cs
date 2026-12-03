using Microsoft.Extensions.Options;
using QuickRedis;
using Atrium.Authorization;
using Atrium.Caching;
using Atrium.Caching.QuickRedis;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Exercises the shared cache provider against a real Redis target, because the point of this provider is
/// that invalidation crosses process boundaries — something a mock cannot show.
/// </summary>
/// <remarks>
/// Uses database 13 by default and only ever removes keys under its own prefix, so a shared developer
/// instance keeps its other data. Override with <c>ATRIUM_REDIS_CONNECTION</c>.
/// </remarks>
public sealed class AtriumRedisCachingTests
{
    const string Prefix = "atrium:test:cache:";

    [Fact]
    public async Task SetGetRoundtrip_DistinguishesCachedNullFromMiss()
    {
        await RedisTarget.SkipUnlessAvailableAsync();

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

    [Fact]
    public async Task EntriesExpireOnTheServer()
    {
        await RedisTarget.SkipUnlessAvailableAsync();

        var (redis, cache) = await CreateCacheAsync();
        await using var _ = redis;

        await cache.SetAsync("short", "value", TimeSpan.FromSeconds(1));
        Assert.NotNull(await cache.GetAsync<string>("short"));

        await Task.Delay(1_400);
        Assert.Null(await cache.GetAsync<string>("short"));
    }

    [Fact]
    public async Task GetOrAddStoresOnceAndSharesTheProducedValue()
    {
        await RedisTarget.SkipUnlessAvailableAsync();

        var (redis, cache) = await CreateCacheAsync();
        await using var _ = redis;
        var calls = 0;

        var entries = await Task.WhenAll(
            Task.Run(() => ProduceAsync(cache)),
            Task.Run(() => ProduceAsync(cache)));

        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.All(entries, entry => Assert.Equal("produced", entry!.Value));

        async Task<AtriumCacheEntry<string>?> ProduceAsync(IAtriumCache target)
            => await target.GetOrAddAsync(
                "cold:key",
                _ =>
                {
                    Interlocked.Increment(ref calls);
                    return ValueTask.FromResult<string?>("produced");
                },
                TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task RemovalStaysInsideTheConfiguredPrefix()
    {
        await RedisTarget.SkipUnlessAvailableAsync();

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

    [Fact]
    public async Task InvalidationReachesAnotherInstance()
    {
        await RedisTarget.SkipUnlessAvailableAsync();

        // Two independent clients stand in for two application nodes sharing one Redis.
        var (firstRedis, firstCache) = await CreateCacheAsync();
        var (secondRedis, secondCache) = await CreateCacheAsync();
        await using var cleanup = firstRedis;
        await using var _ = secondRedis;

        var firstPermission = new AtriumPermissionCache(firstCache, MicrosoftOptions(TimeSpan.FromMinutes(5)));
        var secondPermission = new AtriumPermissionCache(secondCache, MicrosoftOptions(TimeSpan.FromMinutes(5)));
        var granted = new HashSet<string>(StringComparer.Ordinal) { "Docs.Write" };

        await firstPermission.SetAsync(tenantId: 1, userId: "user-7", granted, TestContext.Current.CancellationToken);

        Assert.Equal(granted, await secondPermission.GetAsync(1, "user-7", TestContext.Current.CancellationToken));

        await secondPermission.InvalidateTenantAsync(1, TestContext.Current.CancellationToken);

        // The node that cached the decision must not keep serving it after another node revoked it.
        Assert.Null(await firstPermission.GetAsync(1, "user-7", TestContext.Current.CancellationToken));
    }

    static Microsoft.Extensions.Options.IOptions<AtriumAuthorizationOptions> MicrosoftOptions(TimeSpan ttl)
        => new OptionsWrapper<AtriumAuthorizationOptions>(new AtriumAuthorizationOptions { CacheDuration = ttl });

    static async Task<(IRedisClient Redis, IAtriumCache Cache)> CreateCacheAsync()
    {
        var redis = RedisTarget.Connect();
        var options = new AtriumRedisCachingOptions { KeyPrefix = Prefix, ScanPageSize = 50 };
        var cache = new QuickRedisAtriumCache(redis, new OptionsWrapper<AtriumRedisCachingOptions>(options));

        // Start from a clean namespace so a leftover key from an earlier run cannot satisfy an assertion.
        await cache.ClearAsync();
        return (redis, cache);
    }
}
