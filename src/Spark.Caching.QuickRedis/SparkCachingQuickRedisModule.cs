using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using QuickRedis;
using Spark.Modularity;

namespace Spark.Caching.QuickRedis;

/// <summary>
/// Replaces the in-process cache with a shared QuickRedis backed one.
/// </summary>
/// <remarks>
/// This is the module that makes permission and tenant invalidation cross-instance: with the in-process
/// provider, another node keeps a stale decision until its entry expires. The host still owns the client
/// topology (standalone, replica set, sentinel, or cluster) and the connection string source.
/// </remarks>
[DependsOn(typeof(SparkCachingModule))]
public sealed class SparkCachingQuickRedisModule : SparkModule
{
    /// <inheritdoc />
    public override void ConfigureServices(SparkModuleContext context)
        => context.Services.AddOptions<SparkRedisCachingOptions>()
            .Validate(
                static options =>
                {
                    try
                    {
                        options.Validate();
                        return true;
                    }
                    catch (ArgumentException)
                    {
                        return false;
                    }
                },
                "SparkRedisCachingOptions requires a non-empty KeyPrefix and a scan page size between 10 and 10000.")
            .ValidateOnStart();
}

/// <summary>Registration helpers for the QuickRedis backed cache.</summary>
public static class SparkRedisCachingServiceCollectionExtensions
{
    /// <summary>
    /// Uses an existing <see cref="IRedisClient"/> for <see cref="ISparkCache"/>. Creation stays owned by
    /// whoever built the client; this only points the cache at it.
    /// </summary>
    public static IServiceCollection AddSparkRedisCache(this IServiceCollection services, IRedisClient redis)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(redis);

        return Register(services, provider => redis);
    }

    /// <summary>
    /// Owns a standalone client for <see cref="ISparkCache"/>. It is registered through a factory so the
    /// container disposes its connection pool when the host stops, and an <see cref="IRedisClient"/> the
    /// host already registered keeps priority.
    /// </summary>
    public static IServiceCollection AddSparkRedisCache(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.TryAddSingleton<IRedisClient>(_ => QuickRedisClient.Standalone(connectionString));
        return Register(services, static provider => provider.GetRequiredService<IRedisClient>());
    }

    static IServiceCollection Register(IServiceCollection services, Func<IServiceProvider, IRedisClient> client)
    {
        services.AddOptions<SparkRedisCachingOptions>();
        services.Replace(ServiceDescriptor.Singleton<ISparkCache>(provider => new QuickRedisSparkCache(
            client(provider),
            provider.GetRequiredService<IOptions<SparkRedisCachingOptions>>())));
        return services;
    }
}
