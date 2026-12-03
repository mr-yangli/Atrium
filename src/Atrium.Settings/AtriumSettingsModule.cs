using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Atrium.Caching;
using Atrium.Conventions;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Settings;

/// <summary>
/// Declares settings, their scopes and their resolution chain. The store is a separate assembly, so a host
/// without a database can still use the definitions.
/// </summary>
[DependsOn(
    typeof(AtriumCachingModule),
    typeof(AtriumSecurityModule),
    typeof(AtriumMultiTenancyAbstractionsModule))]
public sealed class AtriumSettingsModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        context.Services.AddOptions<AtriumSettingsOptions>()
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
                "AtriumSettingsOptions requires a ConfigurationPrefix and a non-negative CacheDuration.")
            .ValidateOnStart();
    }

    /// <inheritdoc />
    public override ValueTask OnApplicationInitializationAsync(
        AtriumApplicationContext context,
        CancellationToken cancellationToken)
    {
        // Resolving now runs every provider, so a duplicate or malformed declaration fails the host at
        // startup instead of surfacing as a confusing read failure weeks later.
        _ = context.Services.GetRequiredService<IAtriumSettingDefinitionManager>();
        return ValueTask.CompletedTask;
    }
}
