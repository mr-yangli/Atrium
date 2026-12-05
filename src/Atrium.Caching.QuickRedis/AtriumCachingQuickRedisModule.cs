using Microsoft.Extensions.DependencyInjection;
using Atrium.Modularity;

namespace Atrium.Caching.QuickRedis;

/// <summary>
/// Adapts the cache contract to QuickRedis, so an invalidation reaches every instance at once.
/// </summary>
/// <remarks>
/// <para>
/// A deployment that must share permission and setting state across nodes reads its cache from Redis; with
/// a node-local store, another node keeps a stale decision until its entry expires. The host still owns the
/// client topology (standalone, replica set, sentinel, or cluster) and where the connection string comes
/// from.
/// </para>
/// <para>
/// Two ways to wire it, and configuration is the shorter one: a <c>ConnectionString</c> under
/// <c>Atrium:Caching:Redis</c> registers a standalone client here, so the host writes no registration at
/// all. A host that needs another topology calls <c>AddAtriumRedisCache</c> itself, and the option values
/// still come from that same section.
/// </para>
/// </remarks>
[DependsOn(typeof(AtriumCachingModule))]
public sealed class AtriumCachingQuickRedisModule : AtriumModule
{
    /// <summary>Configuration section holding both the provider options and, optionally, its connection string.</summary>
    public const string SectionName = "Atrium:Caching:Redis";

    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        context.Bind<AtriumRedisCachingOptions>(SectionName)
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

        // A configured connection string is enough to wire the provider. Checking the section directly
        // rather than the bound options is deliberate: this runs while the container is still being built.
        var connectionString = context.Configuration?[SectionName + ":ConnectionString"];
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            context.Services.AddAtriumRedisCache(connectionString);
        }
    }
}
