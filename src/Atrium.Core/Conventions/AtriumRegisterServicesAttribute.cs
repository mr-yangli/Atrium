using Microsoft.Extensions.DependencyInjection;

namespace Atrium.Conventions;

/// <summary>
/// Overrides what the conventions would otherwise do for one implementation.
/// </summary>
/// <remarks>
/// Rule 4 of <c>docs/architecture.md</c> §3.4: the default is <see cref="ServiceLifetime.Scoped"/>, and the
/// exception belongs next to the type that needs it rather than in a registration line that can be forgotten.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AtriumRegisterServicesAttribute(ServiceLifetime lifetime = ServiceLifetime.Scoped) : Attribute
{
    /// <summary>Lifetime for the interface mappings this type produces.</summary>
    public ServiceLifetime Lifetime { get; } = lifetime;

    /// <summary>
    /// Replace the discovered interfaces with this explicit list. Use it when the implementation name does not
    /// match the contract, or when only part of the type's interface surface is a public service.
    /// </summary>
    public Type[] Services { get; init; } = [];

    /// <summary>
    /// Position among the implementations of a collection contract: registration order is resolution
    /// priority, so a contributor that must run first says so here instead of relying on a hand-written list.
    /// </summary>
    public int Order { get; init; }

    /// <summary>Set to skip discovery entirely, for a type a module registers by hand.</summary>
    public bool Ignore { get; init; }
}
