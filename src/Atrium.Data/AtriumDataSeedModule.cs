using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Atrium.Modularity;

namespace Atrium.Data;

/// <summary>Registers the provider-neutral seed runner.</summary>
public sealed class AtriumDataSeedModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
        => context.Services.TryAddScoped<DataSeedRunner>();
}
