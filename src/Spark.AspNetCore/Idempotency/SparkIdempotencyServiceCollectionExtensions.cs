using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Spark.Idempotency;

namespace Spark.AspNetCore.Idempotency;

/// <summary>Registers limits for opt-in idempotent API endpoints.</summary>
public static class SparkIdempotencyServiceCollectionExtensions
{
    /// <summary>
    /// Registers idempotency middleware options. The host must also register a durable store and a
    /// partition resolver; requests fail closed with 503 when the store is unavailable.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Optional request/response limit configuration.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddSparkIdempotency(
        this IServiceCollection services,
        Action<SparkIdempotencyOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var optionsBuilder = services.AddOptions<SparkIdempotencyOptions>();
        if (configure is not null)
        {
            optionsBuilder.Configure(configure);
        }

        optionsBuilder
            .Validate(static options => options.IsValid(),
                "Idempotency request/response limits or retention period are outside supported bounds.")
            .ValidateOnStart();

        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        return services;
    }
}
