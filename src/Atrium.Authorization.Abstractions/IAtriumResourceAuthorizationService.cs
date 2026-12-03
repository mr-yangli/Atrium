using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>Applies resource scoped authorization rules after an application service loads the resource.</summary>
public interface IAtriumResourceAuthorizationService
{
    /// <summary>Evaluates the registered evaluators for the resource type. A denial outranks an allow.</summary>
    ValueTask<ResourceAccessDecision> AuthorizeAsync<TResource>(
        TResource resource,
        string permission,
        CancellationToken cancellationToken = default)
        where TResource : class;

    /// <summary>
    /// Returns the resource when access is allowed, or throws <see cref="AtriumForbiddenException"/>.
    /// Use it in application services instead of comparing the decision by hand.
    /// </summary>
    ValueTask<TResource> RequireAccessAsync<TResource>(
        TResource resource,
        string permission,
        CancellationToken cancellationToken = default)
        where TResource : class;
}
