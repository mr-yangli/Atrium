using Microsoft.AspNetCore.Authorization;

namespace Motte.Authorization;

/// <summary>Builds the policy that a bare permission name stands for.</summary>
public interface IMottePermissionGrantPolicy
{
    /// <summary>Creates a policy for the given permission name.</summary>
    AuthorizationPolicy Build(string permissionName);
}
