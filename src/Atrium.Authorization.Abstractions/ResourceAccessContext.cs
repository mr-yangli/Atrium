using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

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
