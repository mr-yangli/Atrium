using Microsoft.Extensions.DependencyInjection;
using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <inheritdoc />
public sealed class PermissionDefinitionContext : IPermissionDefinitionContext
{
    readonly Dictionary<string, PermissionGroupDefinition> _groups = new(StringComparer.Ordinal);
    readonly List<PermissionGroupDefinition> _order = [];

    /// <inheritdoc />
    public IReadOnlyList<PermissionGroupDefinition> Groups => _order;

    /// <inheritdoc />
    public PermissionGroupDefinition GetOrAddGroup(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_groups.TryGetValue(name, out var existing))
        {
            return existing;
        }

        var group = new PermissionGroupDefinition(name);
        _groups[name] = group;
        _order.Add(group);
        return group;
    }
}
