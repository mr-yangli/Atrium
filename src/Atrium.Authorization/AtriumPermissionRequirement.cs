using Microsoft.AspNetCore.Authorization;

namespace Atrium.Authorization;

/// <summary>Requires one or more Atrium permissions.</summary>
/// <remarks>
/// The requirement carries permission names rather than a resolved grant, so evaluation happens against
/// the ambient subject and tenant at request time instead of being baked into the policy.
/// </remarks>
public sealed class AtriumPermissionRequirement : IAuthorizationRequirement
{
    /// <summary>Creates a permission requirement.</summary>
    /// <param name="permissionNames">Permissions to check.</param>
    /// <param name="requireAllPermissions">
    /// When <see langword="true"/> every name is required; when <see langword="false"/> any one is enough.
    /// </param>
    public AtriumPermissionRequirement(IReadOnlyList<string> permissionNames, bool requireAllPermissions = false)
    {
        ArgumentNullException.ThrowIfNull(permissionNames);
        if (permissionNames.Count == 0)
        {
            throw new ArgumentException("A permission requirement needs at least one permission.", nameof(permissionNames));
        }

        foreach (var name in permissionNames)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
        }

        PermissionNames = permissionNames;
        RequireAllPermissions = requireAllPermissions;
    }

    /// <summary>Gets the permissions this requirement checks.</summary>
    public IReadOnlyList<string> PermissionNames { get; }

    /// <summary>Gets whether every permission is required.</summary>
    public bool RequireAllPermissions { get; }
}
