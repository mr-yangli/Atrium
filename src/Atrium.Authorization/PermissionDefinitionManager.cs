using Microsoft.Extensions.DependencyInjection;
using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>Aggregates the permission definitions contributed by the module graph.</summary>
/// <remarks>
/// The catalog is built once and frozen, so a policy name that no module defines fails at startup or at
/// the first authorization attempt with a clear message, instead of resolving to a policy that silently
/// denies everyone.
/// </remarks>
public sealed class PermissionDefinitionManager : IPermissionDefinitionManager
{
    readonly Dictionary<string, PermissionDefinition> _permissions;
    readonly PermissionDefinition[] _all;

    /// <summary>Builds the catalog from the registered definition providers.</summary>
    public PermissionDefinitionManager(IEnumerable<IPermissionDefinitionProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        var context = new PermissionDefinitionContext();
        foreach (var provider in providers)
        {
            provider.Define(context);
        }

        _permissions = new Dictionary<string, PermissionDefinition>(StringComparer.Ordinal);
        var all = new List<PermissionDefinition>();
        foreach (var group in context.Groups)
        {
            foreach (var permission in group.GetSelfAndChildren())
            {
                if (_permissions.TryGetValue(permission.Name, out var existing))
                {
                    // Two modules claiming one name would make grant records ambiguous.
                    throw new InvalidOperationException(
                        $"Permission '{permission.Name}' is defined twice, in groups '{existing.GroupName}' and '{group.Name}'.");
                }

                _permissions[permission.Name] = permission;
                all.Add(permission);
            }
        }

        _all = [.. all];
    }

    /// <inheritdoc />
    public IReadOnlyList<PermissionDefinition> GetPermissions() => _all;

    /// <inheritdoc />
    public PermissionDefinition? Find(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _permissions.GetValueOrDefault(name);
    }

    /// <inheritdoc />
    public string Require(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Find(name) is null
            ? throw new InvalidOperationException(
                $"Permission '{name}' is not defined. Add it to an IPermissionDefinitionProvider before referencing it in a policy.")
            : name;
    }
}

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

/// <summary>Reads the role names of the ambient subject.</summary>
public static class AtriumRoleNames
{
    static readonly string[] ClaimTypes =
    [
        System.Security.Claims.ClaimTypes.Role,
        "role",
        "roles",
        "groups",
    ];

    /// <summary>Extracts distinct role names from authenticated claims only.</summary>
    public static IReadOnlyList<string> Read(ICurrentUser? user)
    {
        if (user is null || !user.IsAuthenticated)
        {
            return [];
        }

        List<string>? names = null;
        foreach (var claim in user.Claims)
        {
            foreach (var claimType in ClaimTypes)
            {
                if (string.Equals(claim.Type, claimType, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(claim.Value))
                {
                    (names ??= []).Add(claim.Value);
                    break;
                }
            }
        }

        return names is null ? [] : [.. names.Distinct(StringComparer.Ordinal)];
    }
}
