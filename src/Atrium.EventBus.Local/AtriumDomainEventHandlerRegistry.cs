using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace Atrium.EventBus;

/// <summary>
/// Index of the registered domain event handlers by event type, built once from the service collection.
/// </summary>
/// <remarks>
/// <para>
/// A dispatcher that only knows the runtime type of an event has to find the handlers for it. Asking the
/// container for every handler and filtering them by their event type built all of them, dependencies
/// included, for each event type a scope published, and built transient ones again for the next type. The
/// index keeps the event type each registration declares, so a scope constructs only the handlers that run.
/// </para>
/// <para>
/// A registration whose event type is not declared by its type — a factory or an instance, a handler that
/// implements <see cref="IAtriumDomainEventHandler"/> without the generic interface, or one that overrides
/// <see cref="IAtriumDomainEventHandler.EventType"/> — is asked at runtime instead, once per scope.
/// </para>
/// </remarks>
public sealed class AtriumDomainEventHandlerRegistry
{
    static readonly MethodInfo EventTypeGetter =
        typeof(IAtriumDomainEventHandler).GetProperty(nameof(IAtriumDomainEventHandler.EventType))!.GetMethod!;

    readonly Lazy<Index> _index;

    /// <summary>Indexes the handlers of a service collection.</summary>
    /// <param name="services">The collection the handlers are registered in.</param>
    /// <remarks>
    /// The collection is read on first use rather than here: handlers registered after this instance, by a
    /// module or by the host, belong to the index too, and nothing can be added once a provider is built.
    /// </remarks>
    public AtriumDomainEventHandlerRegistry(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _index = new Lazy<Index>(() => Index.Build(services));
    }

    /// <summary>Whether any handler is registered at all.</summary>
    public bool IsEmpty => _index.Value.IsEmpty;

    /// <summary>
    /// The registrations that may handle an event type, in registration order.
    /// </summary>
    /// <returns>
    /// Handlers declared for the event type or for a type it derives from, plus every registration whose
    /// event type is known only from an instance; the caller asks those for their event type.
    /// </returns>
    public IReadOnlyList<Candidate> For(Type eventType)
    {
        ArgumentNullException.ThrowIfNull(eventType);
        return _index.Value.For(eventType);
    }

    /// <summary>One handler registration.</summary>
    /// <param name="Order">Position of the registration; handlers run in this order.</param>
    /// <param name="EventType">
    /// Event type the handler accepts, or null when only the created handler can say, in which case
    /// <see cref="IAtriumDomainEventHandler.EventType"/> of the instance decides.
    /// </param>
    /// <param name="Activate">Creates the handler in the scope of the given provider.</param>
    public readonly record struct Candidate(int Order, Type? EventType, ObjectFactory Activate);

    static IEnumerable<Type> Ancestry(Type eventType)
    {
        for (var current = eventType; current is not null; current = current.BaseType)
        {
            yield return current;
        }

        foreach (var contract in eventType.GetInterfaces())
        {
            yield return contract;
        }
    }

    sealed class Index
    {
        readonly Dictionary<Type, List<Candidate>> _typed = [];
        readonly List<Candidate> _opaque = [];

        /// <summary>Whether no handler at all is registered.</summary>
        public bool IsEmpty => _typed.Count == 0 && _opaque.Count == 0;

        public IReadOnlyList<Candidate> For(Type eventType)
        {
            if (IsEmpty)
            {
                return [];
            }

            // A handler declared for a base event accepts the derived ones: the generic contract is
            // contravariant, which is what makes such an assignment legal to begin with.
            List<Candidate>? matched = null;
            foreach (var declared in Ancestry(eventType))
            {
                if (_typed.TryGetValue(declared, out var entries))
                {
                    (matched ??= []).AddRange(entries);
                }
            }

            if (matched is null)
            {
                return _opaque.Count == 0 ? [] : [.. _opaque];
            }

            matched.AddRange(_opaque);
            matched.Sort(static (left, right) => left.Order.CompareTo(right.Order));
            return matched;
        }

        public static Index Build(IServiceCollection services)
        {
            var index = new Index();
            var order = 0;
            foreach (var descriptor in services)
            {
                // Keyed registrations are not part of the unkeyed handler collection the bus dispatches to.
                if (descriptor.ServiceKey is not null || descriptor.ServiceType != typeof(IAtriumDomainEventHandler))
                {
                    continue;
                }

                index.Add(order++, descriptor);
            }

            return index;
        }

        void Add(int order, ServiceDescriptor descriptor)
        {
            var implementation = descriptor.ImplementationType;
            if (implementation is not null && DeclaredEventType(implementation) is { } eventType)
            {
                if (!_typed.TryGetValue(eventType, out var entries))
                {
                    _typed[eventType] = entries = [];
                }

                entries.Add(new Candidate(order, eventType, ActivatorUtilities.CreateFactory(implementation, Type.EmptyTypes)));
                return;
            }

            _opaque.Add(new Candidate(order, null, ActivationOf(descriptor)));
        }

        static ObjectFactory ActivationOf(ServiceDescriptor descriptor)
            => descriptor.ImplementationInstance is { } instance
                ? (_, _) => instance
                : descriptor.ImplementationFactory is { } factory
                    ? (provider, _) => factory(provider)
                    : descriptor.ImplementationType is { } type
                        ? ActivatorUtilities.CreateFactory(type, Type.EmptyTypes)
                        : static (_, _) => throw new InvalidOperationException(
                            "A registration for 'IAtriumDomainEventHandler' declares no type, factory, or instance.");

        /// <summary>The one event type the handler type declares, or null when its type alone does not settle it.</summary>
        static Type? DeclaredEventType(Type implementation)
        {
            if (!typeof(IAtriumDomainEventHandler).IsAssignableFrom(implementation))
            {
                return null;
            }

            Type? declared = null;
            foreach (var contract in implementation.GetInterfaces())
            {
                if (contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IAtriumDomainEventHandler<>))
                {
                    if (declared is not null)
                    {
                        // Two generic contracts: which one the instance reports is not for the index to guess.
                        return null;
                    }

                    declared = contract.GetGenericArguments()[0];
                }
            }

            // The declared type is only what the instance reports while the property comes from the
            // interface. A handler may implement the property itself and name something else.
            return declared is not null && ReportsTheInterfaceDefault(implementation) ? declared : null;
        }

        static bool ReportsTheInterfaceDefault(Type implementation)
        {
            var map = implementation.GetInterfaceMap(typeof(IAtriumDomainEventHandler));
            for (var i = 0; i < map.InterfaceMethods.Length; i++)
            {
                if (map.InterfaceMethods[i] == EventTypeGetter)
                {
                    return map.TargetMethods[i].DeclaringType is { IsGenericType: true } target
                        && target.GetGenericTypeDefinition() == typeof(IAtriumDomainEventHandler<>);
                }
            }

            return false;
        }
    }
}
