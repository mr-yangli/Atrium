using System.Collections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Spark.Modularity;
using Spark.Uow;

namespace Spark.EventBus;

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
/// </remarks>
public sealed class LocalEventBus(
    IServiceProvider services,
    ISparkUnitOfWorkManager? unitOfWorkManager) : ISparkEventBus
{
    readonly Queue<object> _beforeCommit = new();
    readonly Queue<object> _afterCommit = new();
    readonly Dictionary<Type, IReadOnlyList<ISparkDomainEventHandler>> _handlers = [];

    bool _scheduledBeforeCommit;
    bool _scheduledAfterCommit;

    public ValueTask PublishAsync<TEvent>(TEvent eventData, CancellationToken cancellationToken = default)
        where TEvent : ISparkDomainEvent
    {
        ArgumentNullException.ThrowIfNull(eventData);
        _beforeCommit.Enqueue(eventData);
        return DispatchAsync(beforeCommitPhase: true, cancellationToken);
    }

    public ValueTask PublishAfterCommitAsync<TEvent>(TEvent eventData, CancellationToken cancellationToken = default)
        where TEvent : ISparkDomainEvent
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

    IReadOnlyList<ISparkDomainEventHandler> ResolveHandlers(Type eventType)
    {
        if (_handlers.TryGetValue(eventType, out var cached))
        {
            return cached;
        }

        var matched = new List<ISparkDomainEventHandler>();
        foreach (var candidate in services.GetServices<ISparkDomainEventHandler>())
        {
            if (candidate.EventType == eventType)
            {
                matched.Add(candidate);
            }
        }

        // Registration order is the documented execution order, so it must not be reordered here.
        _handlers[eventType] = matched;
        return matched;
    }
}

/// <summary>Registers in-process domain event dispatch.</summary>
public sealed class SparkEventBusModule : SparkModule
{
    /// <inheritdoc />
    public override void ConfigureServices(SparkModuleContext context)
    {
        // The manager is absent in a scope without persistence, which is a valid query-only use case.
        context.Services.TryAddScoped<ISparkEventBus>(static provider => new LocalEventBus(
            provider,
            provider.GetService<ISparkUnitOfWorkManager>()));
    }
}

/// <summary>Handler registration helpers.</summary>
public static class SparkEventBusServiceCollectionExtensions
{
    /// <summary>
    /// Registers a handler for one domain event type. Multiple handlers for the same event run in
    /// registration order.
    /// </summary>
    public static IServiceCollection AddSparkDomainEventHandler<TEvent, THandler>(this IServiceCollection services)
        where TEvent : ISparkDomainEvent
        where THandler : class, ISparkDomainEventHandler<TEvent>
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTransient<ISparkDomainEventHandler, THandler>();
        return services;
    }
}
