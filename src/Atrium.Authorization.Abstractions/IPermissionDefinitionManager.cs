namespace Atrium.Authorization;

/// <summary>The complete, validated permission catalog for the application.</summary>
public interface IPermissionDefinitionManager
{
    /// <summary>Gets every defined permission, including children.</summary>
    IReadOnlyList<PermissionDefinition> GetPermissions();

    /// <summary>Finds a permission by name, or <see langword="null"/> when it is not defined.</summary>
    PermissionDefinition? Find(string name);

    /// <summary>
    /// Returns the permission name, after confirming it is defined. Unknown policy names must fail here
    /// rather than resolve to an empty policy that denies everyone without saying so.
    /// </summary>
    string Require(string name);
}
