using Motte.AspNetCore.Crypto.DependencyInjection;
using Motte.Modularity;

namespace Motte.AspNetCore.Crypto;

/// <summary>
/// Registers payload protection limits from configuration and contributes the middleware to the pipeline.
/// </summary>
/// <remarks>
/// Limits and clock tolerance are read from <c>Motte:PayloadProtection</c>. The host still supplies the
/// two things no configuration file should hold: a key provider and an atomic replay store. Registering
/// them is what enables the middleware; this module only makes the feature configurable.
/// </remarks>
[DependsOn(typeof(MotteAspNetCoreModule))]
public sealed class MottePayloadProtectionModule : MotteModule
{
    /// <inheritdoc />
    public override void ConfigureServices(MotteModuleContext context)
    {
        if (context.Configuration is { } configuration)
        {
            context.Services.AddMottePayloadProtection(configuration);
        }
        else
        {
            context.Services.AddMottePayloadProtection();
        }
    }
}
