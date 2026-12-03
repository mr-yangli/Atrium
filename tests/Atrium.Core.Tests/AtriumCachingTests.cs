using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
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
    public async Task Store_EvictsSoonestExpiringEntriesBeyondSizeLimit()
    {
        var cache = CreateCache(new AtriumCachingOptions { SizeLimit = 2 });
        await cache.SetAsync("short", "a", TimeSpan.FromMinutes(1));
        await cache.SetAsync("long", "b", TimeSpan.FromMinutes(60));
        await cache.SetAsync("medium", "c", TimeSpan.FromMinutes(10));

        Assert.Null(await cache.GetAsync<string>("short"));
        Assert.NotNull(await cache.GetAsync<string>("long"));
        Assert.NotNull(await cache.GetAsync<string>("medium"));
    }

    [Fact]
    public void AtriumCacheKey_BuildsScopedKeysAndEscapesSeparator()
    {
        var key = AtriumCacheKey.Build("perm", "user", 7L, "acme:eu", null);

        Assert.Equal("perm:user:7:acme%3Aeu:-", key);
        Assert.Throws<ArgumentException>(() => AtriumCacheKey.Build("perm:bad", "user"));
    }

    [Fact]
    public async Task AtriumCachingModule_ValidatesBoundsOnStart()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.Configure<AtriumCachingOptions>(options => options.SizeLimit = 0);
        builder.Services.AddAtriumApplication<CachingHostModule>();
        using var host = builder.Build();

        await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
    }

    [Fact]
    public void AtriumCachingModule_RegistersSharedCacheInstance()
    {
        var services = new ServiceCollection();
        services.AddAtriumApplication<CachingHostModule>();
        using var provider = services.BuildServiceProvider();

        var cache = provider.GetRequiredService<IAtriumCache>();

        Assert.Same(cache, provider.GetRequiredService<IAtriumCache>());
        Assert.IsType<AtriumMemoryCache>(cache);
    }

    static AtriumMemoryCache CreateCache(AtriumCachingOptions? options = null, TestTimeProvider? time = null)
        => new(time ?? new TestTimeProvider(Now), options ?? new AtriumCachingOptions());

    [DependsOn(typeof(AtriumCachingModule))]
    sealed class CachingHostModule : AtriumModule;
}
