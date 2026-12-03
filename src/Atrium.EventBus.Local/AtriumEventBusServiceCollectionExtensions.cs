using System.Collections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Atrium.Modularity;
using Atrium.Uow;

namespace Atrium.EventBus;

/// <summary>Handler registration helpers.</summary>
public static class AtriumEventBusServiceCollectionExtensions
{
    /// <summary>
    /// Registers a handler for one domain event type. Multiple handlers for the same event run in
    /// registration order.
    /// </summary>
    public static IServiceCollection AddAtriumDomainEventHandler<TEvent, THandler>(this IServiceCollection services)
        where TEvent : IAtriumDomainEvent
        where THandler : class, IAtriumDomainEventHandler<TEvent>
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTransient<IAtriumDomainEventHandler, THandler>();
        return services;
    }
}
