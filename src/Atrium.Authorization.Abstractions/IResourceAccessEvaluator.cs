using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>How an evaluator answered for one resource.</summary>
public enum ResourceAccessDecisionKind
{
    /// <summary>This evaluator has no opinion; the next one decides.</summary>
    Undecided = 0,

    /// <summary>Access to this resource is allowed.</summary>
    Allowed = 1,

    /// <summary>Access to this resource is denied, regardless of broader permissions.</summary>
    Denied = 2,
}

/// <summary>A resource authorization decision with a safe reason.</summary>
/// <param name="Kind">Decision.</param>
/// <param name="Reason">
/// Explanation for administrators and audit records. It must not echo secrets, and it is never returned
/// verbatim to an unauthenticated caller.
/// </param>
public readonly record struct ResourceAccessDecision(ResourceAccessDecisionKind Kind, string? Reason = null)
{
    /// <summary>No opinion.</summary>
    public static ResourceAccessDecision Undecided { get; } = new(ResourceAccessDecisionKind.Undecided);

    /// <summary>Allowed.</summary>
    public static ResourceAccessDecision Allow(string? reason = null) => new(ResourceAccessDecisionKind.Allowed, reason);

    /// <summary>Denied.</summary>
    public static ResourceAccessDecision Deny(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new ResourceAccessDecision(ResourceAccessDecisionKind.Denied, reason);
    }
}

/// <summary>Context handed to resource evaluators.</summary>
/// <param name="PermissionName">Permission the caller is trying to exercise.</param>
/// <param name="User">Authenticated subject.</param>
/// <param name="Tenant">Ambient tenant.</param>
/// <param name="Permissions">Checker for broader permission questions, so an evaluator can combine
/// ownership rules with a grant instead of replacing them.</param>
public readonly record struct ResourceAccessContext(
    string PermissionName,
    ICurrentUser? User,
    ICurrentTenant? Tenant,
    IAtriumPermissionChecker Permissions);

/// <summary>Decides access to one loaded instance of a resource.</summary>
/// <remarks>
/// Endpoint policies check whether a subject may perform an action at all. Ownership questions, such as
/// whether this user may read this order, can only be answered after the resource is loaded, which is why
/// the framework exposes them separately instead of pretending route metadata covers them.
/// </remarks>
public interface IResourceAccessEvaluator<in TResource>
    where TResource : class
{
    /// <summary>Evaluates one resource for the given context.</summary>
    ValueTask<ResourceAccessDecision> EvaluateAsync(
        TResource resource,
        ResourceAccessContext context,
        CancellationToken cancellationToken);
}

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

/// <summary>Raised when authorization is refused for an authenticated subject.</summary>
/// <remarks>
/// Kept free of the HTTP layer so application code can throw it; the ASP.NET Core integration maps it to
/// a <c>403</c> envelope. A failure to authenticate is a different condition and must stay <c>401</c>.
/// </remarks>
public sealed class AtriumForbiddenException : Exception
{
    /// <summary>Creates a denial.</summary>
    /// <param name="code">Stable machine-readable code, such as <c>Authz.PermissionDenied</c>.</param>
    /// <param name="message">Public message without secrets.</param>
    /// <param name="permissionName">Permission that was refused, when one applies.</param>
    public AtriumForbiddenException(string code, string message, string? permissionName = null)
        : base(message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Code = code;
        PermissionName = permissionName;
    }

    /// <summary>Gets the machine-readable error code.</summary>
    public string Code { get; }

    /// <summary>Gets the refused permission, when the denial names one.</summary>
    public string? PermissionName { get; }
}
