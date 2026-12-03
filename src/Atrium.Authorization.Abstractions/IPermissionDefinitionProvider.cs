namespace Atrium.Authorization;

/// <summary>Contributes the permissions a module exposes.</summary>
/// <remarks>
/// Definitions are compile-time facts contributed by modules. Granting a permission is data, and naming a
/// permission here without any grant path still leaves it denied, so the two must stay separate.
/// </remarks>
public interface IPermissionDefinitionProvider
{
    /// <summary>Defines this module's permission groups and permissions.</summary>
    void Define(IPermissionDefinitionContext context);
}

/// <summary>Registry passed to <see cref="IPermissionDefinitionProvider"/> implementations.</summary>
public interface IPermissionDefinitionContext
{
    /// <summary>Gets or creates a permission group by name.</summary>
    PermissionGroupDefinition GetOrAddGroup(string name);

    /// <summary>Enumerates the groups contributed so far.</summary>
    IReadOnlyList<PermissionGroupDefinition> Groups { get; }
}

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
