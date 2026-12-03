namespace Atrium.EventBus;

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
