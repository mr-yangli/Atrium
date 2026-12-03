using Microsoft.Extensions.DependencyInjection;

namespace Atrium.Modularity;

public sealed class AtriumApplicationContext(
    IServiceProvider services,
    Type startupModuleType)
{
    public IServiceProvider Services { get; } = services;

    public Type StartupModuleType { get; } = startupModuleType;
}
