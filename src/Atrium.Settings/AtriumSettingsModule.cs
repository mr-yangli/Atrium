using Microsoft.Extensions.DependencyInjection;
using Atrium.Caching;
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
        // The module's own knobs sit one level below the deployment values they govern: Atrium:Settings
        // holds the deployment-level setting values (Atrium:Settings:<name>), so reading the options from
        // that same section would let any setting named like an option overwrite it.
        context.Bind<AtriumSettingsOptions>("Atrium:Settings:Options")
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
