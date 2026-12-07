using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Motte.Modularity;
using Motte.Uow;

namespace Motte.EventBus;

/// <summary>Registers in-process domain event dispatch.</summary>
public sealed class MotteEventBusModule : MotteModule
{
    /// <inheritdoc />
    public override void ConfigureServices(MotteModuleContext context)
    {
        // The index is handed the live collection and reads it on first dispatch, so it also covers the
        // handlers that modules and the host register after this one.
        context.Services.TryAddSingleton(new MotteDomainEventHandlerRegistry(context.Services));

        // The manager is absent in a scope without persistence, which is a valid query-only use case.
        context.Services.TryAddScoped<IMotteEventBus>(static provider => new LocalEventBus(
            provider,
            provider.GetRequiredService<MotteDomainEventHandlerRegistry>(),
            provider.GetService<IMotteUnitOfWorkManager>()));
    }
}
