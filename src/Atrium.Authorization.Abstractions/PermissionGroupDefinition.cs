namespace Atrium.Authorization;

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
