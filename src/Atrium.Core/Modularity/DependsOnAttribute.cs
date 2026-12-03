namespace Atrium.Modularity;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class DependsOnAttribute : Attribute
{
    public DependsOnAttribute(params Type[] moduleTypes)
    {
        ArgumentNullException.ThrowIfNull(moduleTypes);

        if (moduleTypes.Any(moduleType => moduleType is null))
        {
            throw new ArgumentException("Module dependency types cannot contain null.", nameof(moduleTypes));
        }

        ModuleTypes = Array.AsReadOnly(moduleTypes.ToArray());
    }

    public IReadOnlyList<Type> ModuleTypes { get; }
}
