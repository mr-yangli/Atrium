namespace Motte.Modularity;

/// <summary>A validated, dependency-ordered module list.</summary>
public sealed class MotteModuleGraph
{
    MotteModuleGraph(Type startupModuleType, IReadOnlyList<Type> moduleTypes)
    {
        StartupModuleType = startupModuleType;
        ModuleTypes = moduleTypes;
    }

    /// <summary>Root module type.</summary>
    public Type StartupModuleType { get; }

    /// <summary>Modules in initialization order: dependencies before dependents.</summary>
    public IReadOnlyList<Type> ModuleTypes { get; }

/// <summary>Builds the graph for a compile-time root module. See the <c>Create(Type)</c> overload for the rules it enforces.</summary>
    public static MotteModuleGraph Create<TStartupModule>()
        where TStartupModule : MotteModule
        => Create(typeof(TStartupModule));

    /// <summary>Walks <see cref="DependsOnAttribute"/> from the root module, ordering dependencies first and refusing cycles and invalid module types up front. A cycle is a composition bug, so it is reported with the path that closed it rather than producing nondeterministic registration order.</summary>
    public static MotteModuleGraph Create(Type startupModuleType)
    {
        ArgumentNullException.ThrowIfNull(startupModuleType);

        if (!typeof(MotteModule).IsAssignableFrom(startupModuleType)
            || startupModuleType.IsAbstract
            || startupModuleType.ContainsGenericParameters)
        {
            throw new MotteModuleException(
                $"Startup module '{startupModuleType.FullName}' must be a non-abstract, closed MotteModule type.");
        }

        var orderedModules = new List<Type>();
        var discovered = new HashSet<Type>();
        var active = new HashSet<Type>();
        var path = new List<Type>();

        Visit(startupModuleType, discovered, active, path, orderedModules);
        return new MotteModuleGraph(startupModuleType, orderedModules.AsReadOnly());
    }

    static void Visit(
        Type moduleType,
        HashSet<Type> discovered,
        HashSet<Type> active,
        List<Type> path,
        List<Type> orderedModules)
    {
        if (active.Contains(moduleType))
        {
            var cycleStart = path.IndexOf(moduleType);
            var cycle = path.Skip(cycleStart).Append(moduleType);
            throw new MotteModuleException(
                $"Module dependency cycle detected: {string.Join(" -> ", cycle.Select(FormatType))}.");
        }

        if (discovered.Contains(moduleType))
        {
            // A shared dependency is initialized once even when several modules depend on it.
            return;
        }

        active.Add(moduleType);
        path.Add(moduleType);

        var dependencies = moduleType.GetCustomAttributes(typeof(DependsOnAttribute), inherit: false)
            .Cast<DependsOnAttribute>()
            .SingleOrDefault()
            ?.ModuleTypes ?? [];

        // Depth-first post-order gives dependency-first initialization while preserving declaration order.
        foreach (var dependencyType in dependencies)
        {
            if (!typeof(MotteModule).IsAssignableFrom(dependencyType)
                || dependencyType.IsAbstract
                || dependencyType.ContainsGenericParameters)
            {
                throw new MotteModuleException(
                    $"Module '{FormatType(moduleType)}' depends on invalid module type '{FormatType(dependencyType)}'.");
            }

            Visit(dependencyType, discovered, active, path, orderedModules);
        }

        path.RemoveAt(path.Count - 1);
        active.Remove(moduleType);
        discovered.Add(moduleType);
        orderedModules.Add(moduleType);
    }

    static string FormatType(Type type) => type.FullName ?? type.Name;
}
