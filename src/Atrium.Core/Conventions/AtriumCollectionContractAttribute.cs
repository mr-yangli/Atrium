using Microsoft.Extensions.DependencyInjection;

namespace Atrium.Conventions;

/// <summary>
/// Marks a contract that is consumed as a collection, so implementations are discovered instead of
/// hand-listed. <c>IEnumerable&lt;TContract&gt;</c> consumers are the places where a forgotten
/// <c>TryAddEnumerable</c> line silently drops one contributor.
/// </summary>
/// <remarks>
/// The lifetime is declared on the contract rather than on each implementation because the consumer
/// decides it: contributors resolved while building the database schema must be singletons, while request
/// scoped handlers must not be.
/// </remarks>
[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public sealed class AtriumCollectionContractAttribute(ServiceLifetime lifetime) : Attribute
{
    /// <summary>Lifetime used for every discovered implementation.</summary>
    public ServiceLifetime Lifetime { get; } = lifetime;
}
