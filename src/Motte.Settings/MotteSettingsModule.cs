using Microsoft.Extensions.DependencyInjection;
using Motte.Caching;
using Motte.Modularity;
using Motte.MultiTenancy;
using Motte.Security;

namespace Motte.Settings;

/// <summary>
/// Declares settings, their scopes and their resolution chain. The store is a separate assembly, so a host
/// without a database can still use the definitions.
/// </summary>
[DependsOn(
    typeof(MotteCachingModule),
    typeof(MotteSecurityModule),
    typeof(MotteMultiTenancyAbstractionsModule))]
public sealed class MotteSettingsModule : MotteModule
{
    /// <inheritdoc />
    public override void ConfigureServices(MotteModuleContext context)
    {
        // The module's own knobs sit one level below the deployment values they govern: Motte:Settings
        // holds the deployment-level setting values (Motte:Settings:<name>), so reading the options from
        // that same section would let any setting named like an option overwrite it.
        context.Bind<MotteSettingsOptions>("Motte:Settings:Options")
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
                "MotteSettingsOptions requires a ConfigurationPrefix and a non-negative CacheDuration.")
            .ValidateOnStart();
    }

    /// <inheritdoc />
    public override ValueTask OnApplicationInitializationAsync(
        MotteApplicationContext context,
        CancellationToken cancellationToken)
    {
        // Resolving now runs every provider, so a duplicate or malformed declaration fails the host at
        // startup instead of surfacing as a confusing read failure weeks later.
        _ = context.Services.GetRequiredService<IMotteSettingDefinitionManager>();
        return ValueTask.CompletedTask;
    }
}
