using Microsoft.Extensions.Options;
using QuickRedis;
using Motte.Authorization;
using Motte.Caching;
using Motte.Caching.QuickRedis;
using Xunit;

namespace Motte.Core.Tests;

/// <summary>
/// Exercises the shared cache provider against a real Redis target, because the point of this provider is
/// that invalidation crosses process boundaries — something a mock cannot show.
/// </summary>
/// <remarks>
/// Uses database 13 by default and only ever removes keys under its own prefix, so a shared developer
/// instance keeps its other data. Override with <c>MOTTE_REDIS_CONNECTION</c>.
/// </remarks>
public sealed class MotteRedisCachingTests
{
    const string Prefix = "motte:test:cache:";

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

        async Task<MotteCacheEntry<string>?> ProduceAsync(IMotteCache target)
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

        var firstPermission = new MottePermissionCache(firstCache, MicrosoftOptions(TimeSpan.FromMinutes(5)));
        var secondPermission = new MottePermissionCache(secondCache, MicrosoftOptions(TimeSpan.FromMinutes(5)));
        var granted = new HashSet<string>(StringComparer.Ordinal) { "Docs.Write" };
        var token = TestContext.Current.CancellationToken;

        // What the checker does: read the state token, then read and later write under that same token.
        // Deliberately GetStateAsync rather than the tenant epoch alone, because that is the space the
        // production keys live in and this test is about those keys being visible across two nodes.
        var observedEpoch = await firstPermission.GetStateAsync(1, "user-7", token);
        await firstPermission.SetAsync(1, "user-7", observedEpoch, granted, token);

        Assert.Equal(
            granted,
            await secondPermission.GetAsync(
                1, "user-7", await secondPermission.GetStateAsync(1, "user-7", token), token));

        await secondPermission.InvalidateTenantAsync(1, token);

        // The node that cached the decision must not keep serving it after another node revoked it.
        Assert.Null(
            await firstPermission.GetAsync(
                1, "user-7", await firstPermission.GetStateAsync(1, "user-7", token), token));

        // And the decision computed against the pre-revocation state, arriving late, must stay invisible
        // rather than resurrect the revoked grant for a whole cache lifetime.
        await firstPermission.SetAsync(1, "user-7", observedEpoch, granted, token);
        Assert.Null(
            await firstPermission.GetAsync(
                1, "user-7", await firstPermission.GetStateAsync(1, "user-7", token), token));
    }

    [Fact]
    public async Task HashFieldsRoundTripOnTheServer()
    {
        await RedisTarget.SkipUnlessAvailableAsync();

        var (redis, cache) = await CreateCacheAsync();
        await using var _ = redis;

        await cache.HashSetAsync("profile:1", new Dictionary<string, string> { ["name"] = "Ada", ["city"] = "Vienna" });
        await cache.HashSetAsync("profile:1", "nickname", "al");

        Assert.Equal("Ada", await cache.HashGetAsync("profile:1", "name"));
        Assert.Equal(3, (await cache.HashGetAllAsync("profile:1")).Count);
        Assert.True(await cache.HashExistsAsync("profile:1", "nickname"));
        Assert.Null(await cache.HashGetAsync("profile:1", "missing"));
        Assert.Equal(12L, await cache.HashIncrementAsync("profile:1", "logins", 12));
        Assert.Equal("12", await cache.HashGetAsync("profile:1", "logins"));
        Assert.Equal(1L, await cache.HashDeleteAsync("profile:1", ["city", "gone"]));
    }

    [Fact]
    public async Task SetsAndSortedSetsUseServerSemantics()
    {
        await RedisTarget.SkipUnlessAvailableAsync();

        var (redis, cache) = await CreateCacheAsync();
        await using var _ = redis;

        Assert.Equal(2L, await cache.SetAddAsync("tags", ["a", "b", "a"]));
        Assert.Equal(["a", "b"], (await cache.SetMembersAsync("tags")).Order().ToArray());
        Assert.True(await cache.SetContainsAsync("tags", "b"));
        Assert.Equal(1L, await cache.SetRemoveAsync("tags", ["b"]));

        await cache.SortedSetAddAsync("board", new Dictionary<string, double> { ["ada"] = 12, ["grace"] = 30, ["al"] = 5 });
        Assert.Equal(["al", "ada"], await cache.SortedSetRangeAsync("board", 0, 1));
        Assert.Equal(["grace"], await cache.SortedSetRangeAsync("board", -1, -1));
        Assert.Equal(30d, await cache.SortedSetScoreAsync("board", "grace"));
        Assert.Null(await cache.SortedSetScoreAsync("board", "missing"));
    }

    [Fact]
    public async Task LiteralPrefixesDoNotBecomeGlobPatterns()
    {
        await RedisTarget.SkipUnlessAvailableAsync();

        var (redis, cache) = await CreateCacheAsync();
        await using var _ = redis;

        await cache.SetAsync("a*c", "one", TimeSpan.FromMinutes(1));
        await cache.SetAsync("axc", "two", TimeSpan.FromMinutes(1));

        // The caller means a literal prefix. Passing the metacharacter through would turn a narrow removal
        // into a namespace-wide delete.
        await cache.RemoveByPrefixAsync("a*");

        Assert.Null(await cache.GetAsync<string>("a*c"));
        Assert.NotNull(await cache.GetAsync<string>("axc"));
    }

    [Fact]
    public async Task CountersTtlAndExistenceFollowTheServer()
    {
        await RedisTarget.SkipUnlessAvailableAsync();

        var (redis, cache) = await CreateCacheAsync();
        await using var _ = redis;

        Assert.Equal(1L, await cache.IncrementAsync("rate:1"));
        Assert.Equal(4L, await cache.IncrementAsync("rate:1", 3));
        Assert.True(await cache.KeyExistsAsync("rate:1"));
        // Redis reports -1 for a key with no expiry, which the contract maps to TimeSpan.Zero.
        Assert.Equal(TimeSpan.Zero, await cache.TtlAsync("rate:1"));
        Assert.Null(await cache.TtlAsync("absent-key"));

        await cache.SetAsync("session", "value", TimeSpan.FromMinutes(10));
        var ttl = await cache.TtlAsync("session");
        Assert.NotNull(ttl);
        Assert.True(ttl > TimeSpan.Zero && ttl <= TimeSpan.FromMinutes(10));
        Assert.True(await cache.ExpireAsync("session", TimeSpan.FromSeconds(2)));
        Assert.False(await cache.ExpireAsync("absent-key", TimeSpan.FromSeconds(2)));
    }

    static Microsoft.Extensions.Options.IOptions<MotteAuthorizationOptions> MicrosoftOptions(TimeSpan ttl)
        => new OptionsWrapper<MotteAuthorizationOptions>(new MotteAuthorizationOptions { CacheDuration = ttl });

    static async Task<(IRedisClient Redis, IMotteCache Cache)> CreateCacheAsync()
    {
        var redis = RedisTarget.Connect();
        var options = new MotteRedisCachingOptions { KeyPrefix = Prefix, ScanPageSize = 50 };
        var cache = new QuickRedisMotteCache(redis, new OptionsWrapper<MotteRedisCachingOptions>(options));

        // Start from a clean namespace so a leftover key from an earlier run cannot satisfy an assertion.
        await cache.ClearAsync();
        return (redis, cache);
    }
}
