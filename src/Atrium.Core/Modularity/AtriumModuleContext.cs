using Microsoft.Extensions.DependencyInjection;

namespace Atrium.Modularity;

public sealed class AtriumModuleContext(
    IServiceCollection services,
    Type startupModuleType)
{
    public IServiceCollection Services { get; } = services;

    public Type StartupModuleType { get; } = startupModuleType;
}
