using Atrium.Conventions;
using Microsoft.Extensions.DependencyInjection;

namespace Atrium.Authorization;

/// <summary>Decides access to one loaded instance of a resource.</summary>
/// <remarks>
/// Endpoint policies check whether a subject may perform an action at all. Ownership questions, such as
/// whether this user may read this order, can only be answered after the resource is loaded, which is why
/// the framework exposes them separately instead of pretending route metadata covers them.
/// </remarks>
[AtriumCollectionContract(ServiceLifetime.Scoped)]
public interface IResourceAccessEvaluator<in TResource>
    where TResource : class
{
    /// <summary>Evaluates one resource for the given context.</summary>
    ValueTask<ResourceAccessDecision> EvaluateAsync(
        TResource resource,
        ResourceAccessContext context,
        CancellationToken cancellationToken);
}
