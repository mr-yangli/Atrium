using Microsoft.Extensions.DependencyInjection;
using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>
/// Applies resource scoped rules after an application service has loaded the instance.
/// </summary>
/// <remarks>
/// With no evaluator registered for the resource type, the decision is the permission grant itself.
/// Ownership is not inferred from the type: rows loaded through the persistence layer are already tenant
/// filtered, and anything wider belongs in an explicit evaluator so the rule is visible in code.
/// </remarks>
public sealed class AtriumResourceAuthorizationService(
    IServiceProvider services,
    IAtriumPermissionChecker checker,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IPermissionDefinitionManager definitions) : IAtriumResourceAuthorizationService
{
    /// <inheritdoc />
    public async ValueTask<ResourceAccessDecision> AuthorizeAsync<TResource>(
        TResource resource,
        string permission,
        CancellationToken cancellationToken = default)
        where TResource : class
    {
        ArgumentNullException.ThrowIfNull(resource);
        definitions.Require(permission);
        var context = new ResourceAccessContext(permission, currentUser, currentTenant, checker);
        var allowed = false;

        foreach (var evaluator in services.GetServices<IResourceAccessEvaluator<TResource>>())
        {
            var decision = await evaluator
                .EvaluateAsync(resource, context, cancellationToken)
                .ConfigureAwait(false);
            switch (decision.Kind)
            {
                case ResourceAccessDecisionKind.Denied:
                    // A denial from any evaluator is absolute; later evaluators cannot undo it.
                    return decision;
                case ResourceAccessDecisionKind.Allowed:
                    allowed = true;
                    break;
            }
        }

        if (allowed)
        {
            return ResourceAccessDecision.Allow();
        }

        return await checker.IsGrantedAsync(permission, cancellationToken).ConfigureAwait(false)
            ? ResourceAccessDecision.Allow()
            : ResourceAccessDecision.Deny($"The subject does not hold '{permission}'.");
    }

    /// <inheritdoc />
    public async ValueTask<TResource> RequireAccessAsync<TResource>(
        TResource resource,
        string permission,
        CancellationToken cancellationToken = default)
        where TResource : class
    {
        var decision = await AuthorizeAsync(resource, permission, cancellationToken).ConfigureAwait(false);
        if (decision.Kind == ResourceAccessDecisionKind.Denied)
        {
            throw new AtriumForbiddenException(
                "Authz.ResourceDenied",
                "The subject is not allowed to access this resource.",
                permission);
        }

        return resource;
    }
}
