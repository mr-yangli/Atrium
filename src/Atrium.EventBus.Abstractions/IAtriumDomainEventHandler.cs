using Atrium.Conventions;
using Microsoft.Extensions.DependencyInjection;

namespace Atrium.EventBus;

/// <summary>Non-generic view of a domain event handler, used by a dispatcher that only knows the runtime type.</summary>
public interface IAtriumDomainEventHandler
{
    /// <summary>Event type this handler accepts.</summary>
    Type EventType { get; }

    /// <summary>Handles one event instance.</summary>
    ValueTask HandleAsync(object eventData, CancellationToken cancellationToken);
}

/// <summary>Handles one domain event type.</summary>
/// <typeparam name="TEvent">Event handled.</typeparam>
/// <remarks>
/// A pre-commit handler runs inside the unit of work, so its own writes commit or roll back with the
/// originating change. It must not perform irreversible external work: a later rollback would leave that
/// effect behind.
/// </remarks>
[AtriumCollectionContract(ServiceLifetime.Scoped)]
public interface IAtriumDomainEventHandler<in TEvent> : IAtriumDomainEventHandler
    where TEvent : IAtriumDomainEvent
{
    /// <summary>Handles one event.</summary>
    ValueTask HandleAsync(TEvent eventData, CancellationToken cancellationToken);

    /// <inheritdoc />
    Type IAtriumDomainEventHandler.EventType => typeof(TEvent);

    /// <inheritdoc />
    ValueTask IAtriumDomainEventHandler.HandleAsync(object eventData, CancellationToken cancellationToken)
        => HandleAsync((TEvent)eventData, cancellationToken);
}
