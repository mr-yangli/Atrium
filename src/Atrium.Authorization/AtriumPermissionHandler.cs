using Microsoft.AspNetCore.Authorization;

namespace Atrium.Authorization;

/// <summary>Evaluates <see cref="AtriumPermissionRequirement"/> against the ambient subject.</summary>
public sealed class AtriumPermissionHandler(IAtriumPermissionChecker checker) : AuthorizationHandler<AtriumPermissionRequirement>
{
    /// <inheritdoc />
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        AtriumPermissionRequirement requirement)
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
