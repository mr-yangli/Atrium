using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Atrium.Modularity;

namespace Atrium.Caching;

/// <summary>
/// Registers the provider-neutral cache contract with an in-process default implementation.
/// </summary>
/// <remarks>
/// Bounds are validated at startup rather than on first use, so an unbounded or zero-capacity cache
/// fails the host during composition.
/// </remarks>
public sealed class AtriumCachingModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        context.Services.TryAddSingleton(TimeProvider.System);
        context.Services.AddOptions<AtriumCachingOptions>()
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
                "AtriumCachingOptions requires a positive SizeLimit and SweepInterval.")
            .ValidateOnStart();

        context.Services.TryAddSingleton<IAtriumCache>(static provider => new AtriumMemoryCache(
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<IOptions<AtriumCachingOptions>>().Value));
    }
}
