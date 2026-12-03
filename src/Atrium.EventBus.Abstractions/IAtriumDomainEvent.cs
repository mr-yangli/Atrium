namespace Atrium.EventBus;

/// <summary>
/// A fact an aggregate reported while it was changed.
/// </summary>
/// <remarks>
/// A domain event is a same-process, same-transaction statement about what already happened inside an
/// aggregate. It is not an integration message: crossing a process boundary is a different contract with
/// its own versioning, persistence, and delivery guarantees.
/// </remarks>
public interface IAtriumDomainEvent;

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

/// <summary>Publishes domain events into the unit of work that produced them.</summary>
public interface IAtriumEventBus
{
    /// <summary>
    /// Publishes an event whose handlers run before the active unit of work commits, so their writes join
    /// the same transaction. Without an active unit of work, handlers run immediately.
    /// </summary>
    ValueTask PublishAsync<TEvent>(TEvent eventData, CancellationToken cancellationToken = default)
        where TEvent : IAtriumDomainEvent;

    /// <summary>
    /// Publishes an event whose handlers run only after a successful commit, for effects that must not
    /// happen if the transaction is lost. Failures in these handlers are reported rather than turned back
    /// into a failed commit, so the work has to be idempotent or reconcilable.
    /// </summary>
    ValueTask PublishAfterCommitAsync<TEvent>(TEvent eventData, CancellationToken cancellationToken = default)
        where TEvent : IAtriumDomainEvent;
}
