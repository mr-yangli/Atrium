using System.Collections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Atrium.Modularity;
using Atrium.Uow;

namespace Atrium.EventBus;

/// <summary>Registers in-process domain event dispatch.</summary>
public sealed class AtriumEventBusModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        // The manager is absent in a scope without persistence, which is a valid query-only use case.
        context.Services.TryAddScoped<IAtriumEventBus>(static provider => new LocalEventBus(
            provider,
            provider.GetService<IAtriumUnitOfWorkManager>()));
    }
}
