using Microsoft.Extensions.DependencyInjection;
using Atrium.Uow;

namespace Atrium.EventBus;

/// <summary>
/// Dispatches domain events inside the current scope, tied to the active unit of work.
/// </summary>
/// <remarks>
/// <para>
/// Handlers run in registration order, and events raised by a handler are appended to the same queue, so
/// the observable order is breadth-first from the first publish: the cause is handled before the effect it
/// produces. Ordering is within this unit of work only; it is not a message log.
/// </para>
/// <para>
/// Pre-commit handlers share the transaction, so a handler failure aborts the commit and nothing persists.
/// Post-commit handlers run only after the commit landed and their exceptions are reported by the unit of
/// work, which is why a handler there must be safe to repeat or reconcile.
/// </para>
/// <para>
/// The bus is scoped: handlers are resolved from the same dependency injection scope as the unit of work,
/// so they see the same tenant, user, and change tracker.
/// </para>
/// <para>
/// Handlers for an event are looked up in <see cref="AtriumDomainEventHandlerRegistry"/>, which knows the
/// event type each registration declares. A scope therefore constructs only the handlers of the events it
/// publishes, not every handler in the application, and each of them once.
/// </para>
/// </remarks>
public sealed class LocalEventBus(
    IServiceProvider services,
    AtriumDomainEventHandlerRegistry registry,
    IAtriumUnitOfWorkManager? unitOfWorkManager) : IAtriumEventBus
{
    readonly Queue<object> _beforeCommit = new();
    readonly Queue<object> _afterCommit = new();
    readonly Dictionary<Type, IReadOnlyList<IAtriumDomainEventHandler>> _handlers = [];
    readonly Dictionary<int, IAtriumDomainEventHandler> _instances = [];

    bool _scheduledBeforeCommit;
    bool _scheduledAfterCommit;

    /// <inheritdoc />
    public ValueTask PublishAsync<TEvent>(TEvent eventData, CancellationToken cancellationToken = default)
        where TEvent : IAtriumDomainEvent
    {
        ArgumentNullException.ThrowIfNull(eventData);
        _beforeCommit.Enqueue(eventData);
        return DispatchAsync(beforeCommitPhase: true, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask PublishAfterCommitAsync<TEvent>(TEvent eventData, CancellationToken cancellationToken = default)
        where TEvent : IAtriumDomainEvent
    {
        ArgumentNullException.ThrowIfNull(eventData);
        _afterCommit.Enqueue(eventData);
        return DispatchAsync(beforeCommitPhase: false, cancellationToken);
    }

    /// <summary>
    /// Attaches the queue to the unit of work, or drains it inline when the caller has none.
    /// </summary>
    ValueTask DispatchAsync(bool beforeCommitPhase, CancellationToken cancellationToken)
    {
        var unitOfWork = unitOfWorkManager?.Current;
        if (unitOfWork is null)
        {
            return DrainAsync(beforeCommitPhase ? _beforeCommit : _afterCommit, cancellationToken);
        }

        // One callback per phase is enough: it drains the whole queue, including events appended by handlers.
        if (beforeCommitPhase)
        {
            if (_scheduledBeforeCommit)
            {
                return ValueTask.CompletedTask;
            }

            _scheduledBeforeCommit = true;
            unitOfWork.AddPreCommit(token => DrainAsync(_beforeCommit, token));
            return ValueTask.CompletedTask;
        }

        if (_scheduledAfterCommit)
        {
            return ValueTask.CompletedTask;
        }

        _scheduledAfterCommit = true;
        unitOfWork.AddPostCommit(token => DrainAsync(_afterCommit, token));
        return ValueTask.CompletedTask;
    }

    async ValueTask DrainAsync(Queue<object> queue, CancellationToken cancellationToken)
    {
        while (queue.Count > 0)
        {
            // Dequeue first: a handler that publishes appends behind the current batch rather than
            // recursing, which keeps ordering breadth-first and the stack bounded.
            var current = queue.Dequeue();
            foreach (var handler in ResolveHandlers(current.GetType()))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await handler.HandleAsync(current, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    IReadOnlyList<IAtriumDomainEventHandler> ResolveHandlers(Type eventType)
    {
        if (_handlers.TryGetValue(eventType, out var cached))
        {
            return cached;
        }

        List<IAtriumDomainEventHandler>? matched = null;
        foreach (var candidate in registry.For(eventType))
        {
            if (!_instances.TryGetValue(candidate.Order, out var handler))
            {
                // Scoped and transient registrations alike are created once per scope: a handler that
                // serves two event types is one object here, as a scoped registration would be.
                _instances[candidate.Order] = handler = (IAtriumDomainEventHandler)candidate.Activate(services, null);
            }

            if (candidate.EventType is null && !handler.EventType.IsAssignableFrom(eventType))
            {
                // A registration whose event type only the instance knows.
                continue;
            }

            (matched ??= []).Add(handler);
        }

        // Registration order is the documented execution order, so it must not be reordered here.
        IReadOnlyList<IAtriumDomainEventHandler> resolved = matched is null ? [] : matched;
        _handlers[eventType] = resolved;
        return resolved;
    }
}
