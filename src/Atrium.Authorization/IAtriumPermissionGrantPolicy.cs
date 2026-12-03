using Microsoft.AspNetCore.Authorization;

namespace Atrium.Authorization;

/// <summary>Builds the policy that a bare permission name stands for.</summary>
public interface IAtriumPermissionGrantPolicy
{
    /// <summary>Creates a policy for the given permission name.</summary>
    AuthorizationPolicy Build(string permissionName);
}
