namespace Atrium.Authorization;

/// <summary>A named application permission with stable identity for policy and grant storage.</summary>
/// <remarks>
/// The name is the contract: it appears in endpoint metadata, grant records, and API clients, so it must
/// change only through a deliberate rename that also migrates stored grants.
/// </remarks>
public sealed class PermissionDefinition
{
    /// <summary>Creates a permission definition.</summary>
    /// <param name="name">Stable machine name, conventionally <c>Group.Action</c>.</param>
    /// <param name="displayName">Short human readable label for administration screens.</param>
    /// <param name="description">What the permission allows.</param>
    public PermissionDefinition(string name, string displayName, string? description = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        Name = name;
        DisplayName = displayName;
        Description = description;
    }

    /// <summary>Gets the stable permission name.</summary>
    public string Name { get; }

    /// <summary>Gets the administration label.</summary>
    public string DisplayName { get; }

    /// <summary>Gets the description shown to administrators.</summary>
    public string? Description { get; }

    /// <summary>Gets the group this permission belongs to.</summary>
    public string GroupName { get; internal set; } = string.Empty;

    /// <summary>Gets the parent permission name, when this permission is a child of another.</summary>
    public string? ParentName { get; private set; }

    /// <summary>Gets the permissions granted together with this one.</summary>
    public IReadOnlyList<PermissionDefinition> Children => _children;

    readonly List<PermissionDefinition> _children = [];

    /// <summary>Declares a child permission, used for menus and hierarchical administration.</summary>
    public PermissionDefinition AddChild(string name, string displayName, string? description = null)
    {
        var child = new PermissionDefinition(name, displayName, description)
        {
            GroupName = GroupName,
            ParentName = Name,
        };
        _children.Add(child);
        return child;
    }

    internal void SetParent(string? parentName) => ParentName = parentName;
}

/// <summary>A top level grouping of permissions, usually one per business module.</summary>
public sealed class PermissionGroupDefinition
{
    readonly List<PermissionDefinition> _permissions = [];

    /// <summary>Creates a permission group.</summary>
    /// <param name="name">Group name, typically the module name.</param>
    public PermissionGroupDefinition(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>Gets the group name.</summary>
    public string Name { get; }

    /// <summary>Gets the permissions declared in this group.</summary>
    public IReadOnlyList<PermissionDefinition> Permissions => _permissions;

    /// <summary>Declares a permission in this group.</summary>
    public PermissionDefinition AddPermission(string name, string displayName, string? description = null)
    {
        var permission = new PermissionDefinition(name, displayName, description) { GroupName = Name };
        _permissions.Add(permission);
        return permission;
    }

    /// <summary>Enumerates this group's permissions including nested children.</summary>
    public IEnumerable<PermissionDefinition> GetSelfAndChildren()
    {
        foreach (var permission in _permissions)
        {
            yield return permission;
            foreach (var child in permission.Children.SelectMany(static child => child.Flatten()))
            {
                yield return child;
            }
        }
    }
}

internal static class PermissionDefinitionExtensions
{
    internal static IEnumerable<PermissionDefinition> Flatten(this PermissionDefinition permission)
    {
        yield return permission;
        foreach (var child in permission.Children.SelectMany(Flatten))
        {
            yield return child;
        }
    }
}
