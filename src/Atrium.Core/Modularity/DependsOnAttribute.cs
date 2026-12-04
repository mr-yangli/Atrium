namespace Atrium.Modularity;

/// <summary>Declares the modules that must be configured and initialized before this one.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class DependsOnAttribute : Attribute
{
    /// <summary>Lists the required modules.</summary>
    public DependsOnAttribute(params Type[] moduleTypes)
    {
        ArgumentNullException.ThrowIfNull(moduleTypes);

        if (moduleTypes.Any(moduleType => moduleType is null))
        {
            throw new ArgumentException("Module dependency types cannot contain null.", nameof(moduleTypes));
        }

        ModuleTypes = Array.AsReadOnly(moduleTypes.ToArray());
    }

    /// <summary>Declared dependencies, in declaration order.</summary>
    public IReadOnlyList<Type> ModuleTypes { get; }
}
