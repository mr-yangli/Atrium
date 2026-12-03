using Microsoft.Extensions.DependencyInjection;

namespace Atrium.Modularity;

public abstract class AtriumModule
{
    public virtual void PreConfigureServices(AtriumModuleContext context)
    {
    }

    public virtual void ConfigureServices(AtriumModuleContext context)
    {
    }

    public virtual void PostConfigureServices(AtriumModuleContext context)
    {
    }

    public virtual ValueTask OnPreApplicationInitializationAsync(
        AtriumApplicationContext context,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;

    public virtual ValueTask OnApplicationInitializationAsync(
        AtriumApplicationContext context,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;

    public virtual ValueTask OnPostApplicationInitializationAsync(
        AtriumApplicationContext context,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;

    public virtual ValueTask OnApplicationShutdownAsync(
        AtriumApplicationContext context,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
