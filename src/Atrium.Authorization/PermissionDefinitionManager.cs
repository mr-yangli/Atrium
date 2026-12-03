using Atrium.Conventions;
using Microsoft.Extensions.DependencyInjection;

namespace Atrium.Authorization;

/// <summary>Aggregates the permission definitions contributed by the module graph.</summary>
/// <remarks>
/// The catalog is built once and frozen, so a policy name that no module defines fails at startup or at
/// the first authorization attempt with a clear message, instead of resolving to a policy that silently
/// denies everyone.
/// </remarks>
[AtriumRegisterServices(ServiceLifetime.Singleton)]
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
