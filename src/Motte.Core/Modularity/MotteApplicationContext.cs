namespace Motte.Modularity;

/// <summary>Creates the context over a built provider.</summary>
public sealed class MotteApplicationContext(
    IServiceProvider services,
    Type startupModuleType)
{
    /// <summary>Resolved service provider the module may use during initialization.</summary>
    public IServiceProvider Services { get; } = services;

    /// <summary>Root module of the graph.</summary>
    public Type StartupModuleType { get; } = startupModuleType;
}
