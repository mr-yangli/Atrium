using Microsoft.Extensions.DependencyInjection;

namespace Motte.EventBus;

/// <summary>Handler registration helpers.</summary>
public static class MotteEventBusServiceCollectionExtensions
{
    /// <summary>
    /// Registers a handler for one domain event type. Multiple handlers for the same event run in
    /// registration order.
    /// </summary>
    public static IServiceCollection AddMotteDomainEventHandler<TEvent, THandler>(this IServiceCollection services)
        where TEvent : IMotteDomainEvent
        where THandler : class, IMotteDomainEventHandler<TEvent>
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTransient<IMotteDomainEventHandler, THandler>();
        return services;
    }
}
