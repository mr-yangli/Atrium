using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using QuickRedis;
using Atrium.Modularity;

namespace Atrium.Caching.QuickRedis;

/// <summary>
/// Replaces the in-process cache with a shared QuickRedis backed one.
/// </summary>
/// <remarks>
/// This is the module that makes permission and tenant invalidation cross-instance: with the in-process
/// provider, another node keeps a stale decision until its entry expires. The host still owns the client
/// topology (standalone, replica set, sentinel, or cluster) and the connection string source.
/// </remarks>
[DependsOn(typeof(AtriumCachingModule))]
public sealed class AtriumCachingQuickRedisModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
        => context.Services.AddOptions<AtriumRedisCachingOptions>()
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
                "AtriumRedisCachingOptions requires a non-empty KeyPrefix and a scan page size between 10 and 10000.")
            .ValidateOnStart();
}
