using Atrium.AspNetCore.Crypto.DependencyInjection;
using Atrium.Modularity;

namespace Atrium.AspNetCore.Crypto;

/// <summary>
/// Registers payload protection limits from configuration and contributes the middleware to the pipeline.
/// </summary>
/// <remarks>
/// Limits and clock tolerance are read from <c>Atrium:PayloadProtection</c>. The host still supplies the
/// two things no configuration file should hold: a key provider and an atomic replay store. Registering
/// them is what enables the middleware; this module only makes the feature configurable.
/// </remarks>
[DependsOn(typeof(AtriumAspNetCoreModule))]
public sealed class AtriumPayloadProtectionModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        if (context.Configuration is { } configuration)
        {
            context.Services.AddAtriumPayloadProtection(configuration);
        }
        else
        {
            context.Services.AddAtriumPayloadProtection();
        }
    }
}
