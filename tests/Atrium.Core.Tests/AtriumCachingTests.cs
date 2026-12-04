using Microsoft.Extensions.DependencyInjection;
using Atrium.Caching;
using Atrium.Modularity;
using Xunit;

namespace Atrium.Core.Tests;

public sealed class AtriumCachingTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetAsync_MissingKeyIsNotAnEntry()
    {
        var cache = CreateCache();

        Assert.Null(await cache.GetAsync<string>("absent"));
    }

    [Fact]
    public async Task SetAsync_CachesNullSeparatelyFromMiss()
    {
        var cache = CreateCache();
        await cache.SetAsync<string?>("user:42", null, TimeSpan.FromMinutes(5));

        var entry = await cache.GetAsync<string>("user:42");

        Assert.NotNull(entry);
        Assert.Null(entry.Value);
        Assert.True(await cache.GetAsync<string>("user:43") is null);
    }

    [Fact]
    public async Task GetAsync_DoesNotReturnValueOfAnotherClrType()
    {
        var cache = CreateCache();
        await cache.SetAsync("shared", "text", TimeSpan.FromMinutes(5));

        Assert.Null(await cache.GetAsync<int>("shared"));
    }

    [Fact]
    public async Task GetAsync_DropsExpiredEntry()
    {
        var time = new TestTimeProvider(Now);
        var cache = CreateCache(time: time);
        await cache.SetAsync("session", "value", TimeSpan.FromMinutes(1));

        time.Advance(TimeSpan.FromMinutes(1));

        Assert.Null(await cache.GetAsync<string>("session"));
    }

    [Fact]
    public async Task GetOrAddAsync_RunsFactoryOnceForConcurrentMisses()
    {
        var cache = CreateCache();
        var calls = 0;

        var entries = await Task.WhenAll(
            Task.Run(() => ProduceAsync(cache)),
            Task.Run(() => ProduceAsync(cache)),
            Task.Run(() => ProduceAsync(cache)));

        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.All(entries, entry => Assert.Equal("value", entry.Value));

        async Task<AtriumCacheEntry<string>> ProduceAsync(IAtriumCache target)
        {
            return await target.GetOrAddAsync(
                "perm:user-1",
                async _ =>
                {
                    Interlocked.Increment(ref calls);
                    await Task.Delay(20);
                    return "value";
                },
                TimeSpan.FromMinutes(1));
        }
    }

    [Fact]
    public async Task GetOrAddAsync_DoesNotCacheFactoryFailure()
    {
        var cache = CreateCache();
        var calls = 0;

        // A store outage must surface, not leave an empty entry behind that hides the retry.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await cache.GetOrAddAsync<string>(
                    "perm:broken",
                    _ =>
                    {
                        Interlocked.Increment(ref calls);
                        return ValueTask.FromException<string?>(new InvalidOperationException("store unavailable"));
                    },
                    TimeSpan.FromMinutes(1));
            }
            catch (InvalidOperationException)
            {
            }
        }

        var retry = await cache.GetOrAddAsync(
            "perm:broken",
            _ =>
            {
                Interlocked.Increment(ref calls);
                return ValueTask.FromResult<string?>("recovered");
            },
            TimeSpan.FromMinutes(1));

        Assert.Equal("recovered", retry.Value);
        Assert.Equal(4, calls);
    }

    [Fact]
    public async Task RemoveByPrefixAsync_DropsGroupAndRejectsBlankPrefix()
    {
        var cache = CreateCache();
        await cache.SetAsync("perm:tenant:1:user:7", "read", TimeSpan.FromMinutes(5));
        await cache.SetAsync("perm:tenant:1:user:8", "read", TimeSpan.FromMinutes(5));
        await cache.SetAsync("perm:tenant:2:user:9", "read", TimeSpan.FromMinutes(5));

        await cache.RemoveByPrefixAsync("perm:tenant:1:");

        Assert.Null(await cache.GetAsync<string>("perm:tenant:1:user:7"));
        Assert.Null(await cache.GetAsync<string>("perm:tenant:1:user:8"));
        Assert.NotNull(await cache.GetAsync<string>("perm:tenant:2:user:9"));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.RemoveByPrefixAsync(" ").AsTask());
    }

    [Fact]
    public async Task RemoveByPatternAsync_MatchesSegmentsAndIgnoresUnrelatedKeys()
    {
        var cache = CreateCache();
        await cache.SetAsync("authz:grants:t1:u7", "a", TimeSpan.FromMinutes(5));
        await cache.SetAsync("authz:grants:t2:u7", "b", TimeSpan.FromMinutes(5));
        await cache.SetAsync("authz:grants:t1:u8", "c", TimeSpan.FromMinutes(5));
        await cache.SetAsync("authz:other:t1:u7", "d", TimeSpan.FromMinutes(5));

        await cache.RemoveByPatternAsync("authz:grants:*:u7");

        Assert.Null(await cache.GetAsync<string>("authz:grants:t1:u7"));
        Assert.Null(await cache.GetAsync<string>("authz:grants:t2:u7"));
        Assert.NotNull(await cache.GetAsync<string>("authz:grants:t1:u8"));
        Assert.NotNull(await cache.GetAsync<string>("authz:other:t1:u7"));
    }

    [Fact]
    public async Task RemoveByPatternAsync_SupportsPrefixSuffixExactAndNoMatch()
    {
        var cache = CreateCache();
        await cache.SetAsync("perm:tenant:1", "a", TimeSpan.FromMinutes(5));
        await cache.SetAsync("perm:tenant:2", "b", TimeSpan.FromMinutes(5));
        await cache.SetAsync("report:cache", "c", TimeSpan.FromMinutes(5));

        await cache.RemoveByPatternAsync("perm:*");
        Assert.Null(await cache.GetAsync<string>("perm:tenant:1"));
        Assert.Null(await cache.GetAsync<string>("perm:tenant:2"));
        Assert.NotNull(await cache.GetAsync<string>("report:cache"));

        // A pattern without a wildcard behaves as an exact removal.
        await cache.RemoveByPatternAsync("report:cache");
        Assert.Null(await cache.GetAsync<string>("report:cache"));

        await cache.RemoveByPatternAsync("nothing:*:here");
        await Assert.ThrowsAsync<ArgumentException>(() => cache.RemoveByPatternAsync(" ").AsTask());
    }

    [Fact]
    public async Task ClearAsync_DropsEverythingAndSetValidatesLifetime()
    {
        var cache = CreateCache();
        await cache.SetAsync("a", 1, TimeSpan.FromMinutes(1));

        await cache.ClearAsync();

        Assert.Null(await cache.GetAsync<int>("a"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            cache.SetAsync("b", 1, TimeSpan.Zero).AsTask());
    }


    [Fact]
    public void RedisNamespaceDefaultsToTheOwnPrefixOfTheApplication()
    {
        var options = new Atrium.Caching.QuickRedis.AtriumRedisCachingOptions();

        // A constant default would let two applications on one Redis database serve each other entries with
        // identical keys and identical shapes, and one clear would drop the neighbours.
        Assert.StartsWith("atrium:", options.ResolveKeyPrefix(), StringComparison.Ordinal);
        Assert.EndsWith(":cache:", options.ResolveKeyPrefix(), StringComparison.Ordinal);

        options.KeyPrefix = "shop:";
        Assert.Equal("shop:", options.ResolveKeyPrefix());
    }
    [Fact]
    public async Task CountersAndTtlBehaveAsTheContractDocuments()
    {
        var time = new TestTimeProvider(Now);
        var cache = CreateCache(time);

        Assert.Equal(1, await cache.IncrementAsync("rate:1"));
        Assert.Equal(4, await cache.IncrementAsync("rate:1", 3));
        Assert.True(await cache.KeyExistsAsync("rate:1"));
        Assert.Null(await cache.TtlAsync("absent"));

        await cache.SetAsync("session", "value", TimeSpan.FromMinutes(10));
        Assert.NotNull(await cache.TtlAsync("session"));
        Assert.True(await cache.ExpireAsync("session", TimeSpan.FromMinutes(1)));
        time.Advance(TimeSpan.FromMinutes(2));
        Assert.False(await cache.KeyExistsAsync("session"));
        Assert.False(await cache.ExpireAsync("session", TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public async Task HashFieldsRoundTripAndIncrement()
    {
        var cache = CreateCache();

        await cache.HashSetAsync("profile:1", new Dictionary<string, string> { ["name"] = "Ada", ["city"] = "Vienna" });
        await cache.HashSetAsync("profile:1", "nickname", "al");

        Assert.Equal("Ada", await cache.HashGetAsync("profile:1", "name"));
        Assert.Equal(3, (await cache.HashGetAllAsync("profile:1")).Count);
        Assert.True(await cache.HashExistsAsync("profile:1", "nickname"));
        Assert.Null(await cache.HashGetAsync("profile:1", "missing"));
        Assert.Equal(1L, await cache.HashDeleteAsync("profile:1", ["city", "gone"]));
        Assert.Equal(7L, await cache.HashIncrementAsync("profile:1", "logins", 7));
        Assert.Equal(12L, await cache.HashIncrementAsync("profile:1", "logins", 5));
        Assert.Equal("12", await cache.HashGetAsync("profile:1", "logins"));
    }

    [Fact]
    public async Task SetMembersAreUniqueAndRemovable()
    {
        var cache = CreateCache();

        Assert.Equal(2L, await cache.SetAddAsync("tags", ["a", "b", "a"]));
        Assert.Equal(["a", "b"], await cache.SetMembersAsync("tags"));
        Assert.True(await cache.SetContainsAsync("tags", "b"));
        Assert.False(await cache.SetContainsAsync("tags", "z"));
        Assert.Equal(1L, await cache.SetRemoveAsync("tags", ["b"]));
        Assert.Empty(await cache.SetMembersAsync("missing"));
    }

    [Fact]
    public async Task SortedSetRangeOrdersByScore()
    {
        var cache = CreateCache();

        await cache.SortedSetAddAsync("board", new Dictionary<string, double> { ["ada"] = 12, ["grace"] = 30, ["al"] = 5 });

        Assert.Equal(["al", "ada"], await cache.SortedSetRangeAsync("board", 0, 1));
        Assert.Equal(["grace"], await cache.SortedSetRangeAsync("board", -1, -1));
        Assert.Equal(30d, await cache.SortedSetScoreAsync("board", "grace"));
        Assert.Null(await cache.SortedSetScoreAsync("board", "missing"));
        // Re-adding an existing member updates the score without growing the set.
        Assert.Equal(0L, await cache.SortedSetAddAsync("board", new Dictionary<string, double> { ["al"] = 99 }));
        Assert.Equal(["ada", "grace", "al"], await cache.SortedSetRangeAsync("board", 0, -1));
    }

    [Fact]
    public async Task RemoveByPatternAlsoDropsHashAndSetEntries()
    {
        var cache = CreateCache();
        await cache.SetAsync("perm:1", "value", TimeSpan.FromMinutes(5));
        await cache.HashSetAsync("perm:2", "field", "value");
        await cache.SetAddAsync("other", ["member"]);

        await cache.RemoveByPrefixAsync("perm:");

        Assert.Null(await cache.GetAsync<string>("perm:1"));
        Assert.Empty(await cache.HashGetAllAsync("perm:2"));
        Assert.Single(await cache.SetMembersAsync("other"));
    }

    [Fact]
    public void AtriumCacheKey_BuildsScopedKeysAndEscapesSeparator()
    {
        var key = AtriumCacheKey.Build("perm", "user", 7L, "acme:eu", null);

        Assert.Equal("perm:user:7:acme%3Aeu:-", key);
        Assert.Throws<ArgumentException>(() => AtriumCacheKey.Build("perm:bad", "user"));
    }

    [Fact]
    public void AtriumCachingModule_RegistersNoProvider()
    {
        var services = new ServiceCollection();
        // The scan is switched off to see what the module alone provides: a host with no provider must fail
        // loudly when something needs a cache, rather than silently getting a node-local one.
        services.AddAtriumApplication<CacheConsumerModule>(static discovery => discovery.IsEnabled = false);
        using var provider = services.BuildServiceProvider();

        Assert.Null(provider.GetService<IAtriumCache>());
        var exception = Assert.Throws<InvalidOperationException>(
            () => provider.GetRequiredService<Atrium.Authorization.IAtriumPermissionCache>());
        Assert.Contains(nameof(IAtriumCache), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void HostProvidedCacheIsResolvable()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddAtriumApplication<CachingHostModule>();
        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IAtriumCache>());
        Assert.Same(provider.GetRequiredService<IAtriumCache>(), provider.GetRequiredService<IAtriumCache>());
    }

    static AtriumTestCache CreateCache(TestTimeProvider? time = null) => new(time ?? new TestTimeProvider(Now));

    [DependsOn(typeof(AtriumCachingModule))]
    sealed class CachingHostModule : AtriumModule;

    [DependsOn(typeof(AtriumCachingModule), typeof(Atrium.Authorization.AtriumAuthorizationModule))]
    sealed class CacheConsumerModule : AtriumModule;
}
