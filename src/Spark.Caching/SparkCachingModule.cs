using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Spark.Modularity;

namespace Spark.Caching;

/// <summary>
/// Registers the provider-neutral cache contract with an in-process default implementation.
/// </summary>
/// <remarks>
/// Bounds are validated at startup rather than on first use, so an unbounded or zero-capacity cache
/// fails the host during composition.
/// </remarks>
public sealed class SparkCachingModule : SparkModule
{
    /// <inheritdoc />
    public override void ConfigureServices(SparkModuleContext context)
    {
        context.Services.TryAddSingleton(TimeProvider.System);
        context.Services.AddOptions<SparkCachingOptions>()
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
                "SparkCachingOptions requires a positive SizeLimit and SweepInterval.")
            .ValidateOnStart();

        context.Services.TryAddSingleton<ISparkCache>(static provider => new SparkMemoryCache(
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<IOptions<SparkCachingOptions>>().Value));
    }
}
