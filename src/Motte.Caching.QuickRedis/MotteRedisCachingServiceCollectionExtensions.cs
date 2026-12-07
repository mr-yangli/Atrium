using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using QuickRedis;

namespace Motte.Caching.QuickRedis;

/// <summary>Registration helpers for the QuickRedis backed cache.</summary>
public static class MotteRedisCachingServiceCollectionExtensions
{
    /// <summary>
    /// Uses an existing <see cref="IRedisClient"/> for <see cref="IMotteCache"/>. Creation stays owned by
    /// whoever built the client; this only points the cache at it.
    /// </summary>
    public static IServiceCollection AddMotteRedisCache(this IServiceCollection services, IRedisClient redis)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(redis);

        return Register(services, provider => redis);
    }

    /// <summary>
    /// Owns a standalone client for <see cref="IMotteCache"/>. It is registered through a factory so the
    /// container disposes its connection pool when the host stops, and an <see cref="IRedisClient"/> the
    /// host already registered keeps priority.
    /// </summary>
    public static IServiceCollection AddMotteRedisCache(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.TryAddSingleton<IRedisClient>(_ => QuickRedisClient.Standalone(connectionString));
        return Register(services, static provider => provider.GetRequiredService<IRedisClient>());
    }

    static IServiceCollection Register(IServiceCollection services, Func<IServiceProvider, IRedisClient> client)
    {
        services.AddOptions<MotteRedisCachingOptions>();
        services.Replace(ServiceDescriptor.Singleton<IMotteCache>(provider => new QuickRedisMotteCache(
            client(provider),
            provider.GetRequiredService<IOptions<MotteRedisCachingOptions>>())));
        return services;
    }
}
