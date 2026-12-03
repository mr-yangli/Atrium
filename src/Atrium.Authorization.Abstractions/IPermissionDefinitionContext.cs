namespace Atrium.Authorization;

/// <summary>Registry passed to <see cref="IPermissionDefinitionProvider"/> implementations.</summary>
public interface IPermissionDefinitionContext
{
    /// <summary>Gets or creates a permission group by name.</summary>
    PermissionGroupDefinition GetOrAddGroup(string name);

    /// <summary>Enumerates the groups contributed so far.</summary>
    IReadOnlyList<PermissionGroupDefinition> Groups { get; }
}
