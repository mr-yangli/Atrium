namespace Spark.Modularity;

public sealed class SparkModuleGraph
{
    SparkModuleGraph(Type startupModuleType, IReadOnlyList<Type> moduleTypes)
    {
        StartupModuleType = startupModuleType;
        ModuleTypes = moduleTypes;
    }

    public Type StartupModuleType { get; }

    public IReadOnlyList<Type> ModuleTypes { get; }

    public static SparkModuleGraph Create<TStartupModule>()
        where TStartupModule : SparkModule
        => Create(typeof(TStartupModule));

    public static SparkModuleGraph Create(Type startupModuleType)
    {
        ArgumentNullException.ThrowIfNull(startupModuleType);

        if (!typeof(SparkModule).IsAssignableFrom(startupModuleType)
            || startupModuleType.IsAbstract
            || startupModuleType.ContainsGenericParameters)
        {
            throw new SparkModuleException(
                $"Startup module '{startupModuleType.FullName}' must be a non-abstract, closed SparkModule type.");
        }

        var orderedModules = new List<Type>();
        var discovered = new HashSet<Type>();
        var active = new HashSet<Type>();
        var path = new List<Type>();

        Visit(startupModuleType, discovered, active, path, orderedModules);
        return new SparkModuleGraph(startupModuleType, orderedModules.AsReadOnly());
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
            throw new SparkModuleException(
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
            if (!typeof(SparkModule).IsAssignableFrom(dependencyType)
                || dependencyType.IsAbstract
                || dependencyType.ContainsGenericParameters)
            {
                throw new SparkModuleException(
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
