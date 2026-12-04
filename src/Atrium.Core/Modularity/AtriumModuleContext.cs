using Microsoft.Extensions.DependencyInjection;

namespace Atrium.Modularity;

/// <summary>Context handed to a module's configuration hooks.</summary>
public sealed class AtriumModuleContext(
    IServiceCollection services,
    Type startupModuleType)
{
    /// <summary>Service collection the module registers into.</summary>
    public IServiceCollection Services { get; } = services;

    /// <summary>Root module of the graph being configured.</summary>
    public Type StartupModuleType { get; } = startupModuleType;
}
