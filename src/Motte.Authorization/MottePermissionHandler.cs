using Microsoft.AspNetCore.Authorization;

namespace Motte.Authorization;

/// <summary>Evaluates <see cref="MottePermissionRequirement"/> against the ambient subject.</summary>
public sealed class MottePermissionHandler(IMottePermissionChecker checker) : AuthorizationHandler<MottePermissionRequirement>
{
    /// <inheritdoc />
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        MottePermissionRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(requirement);
        var states = await checker.IsGrantedAsync([.. requirement.PermissionNames], CancellationToken.None)
            .ConfigureAwait(false);

        var satisfied = requirement.RequireAllPermissions;
        foreach (var name in requirement.PermissionNames)
        {
            var granted = states.TryGetValue(name, out var value) && value;
            if (requirement.RequireAllPermissions)
            {
                satisfied &= granted;
            }
            else if (granted)
            {
                satisfied = true;
                break;
            }
        }

        if (satisfied)
        {
            context.Succeed(requirement);
        }
    }
}
