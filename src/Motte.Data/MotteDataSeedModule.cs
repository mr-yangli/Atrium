using Microsoft.Extensions.DependencyInjection.Extensions;
using Motte.Modularity;

namespace Motte.Data;

/// <summary>Registers the provider-neutral seed runner.</summary>
public sealed class MotteDataSeedModule : MotteModule
{
    /// <inheritdoc />
    public override void ConfigureServices(MotteModuleContext context)
        => context.Services.TryAddScoped<DataSeedRunner>();
}
