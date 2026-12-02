using Microsoft.Extensions.DependencyInjection;

namespace Spark.Modularity;

public abstract class SparkModule
{
    public virtual void PreConfigureServices(SparkModuleContext context)
    {
    }

    public virtual void ConfigureServices(SparkModuleContext context)
    {
    }

    public virtual void PostConfigureServices(SparkModuleContext context)
    {
    }

    public virtual ValueTask OnPreApplicationInitializationAsync(
        SparkApplicationContext context,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;

    public virtual ValueTask OnApplicationInitializationAsync(
        SparkApplicationContext context,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;

    public virtual ValueTask OnPostApplicationInitializationAsync(
        SparkApplicationContext context,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;

    public virtual ValueTask OnApplicationShutdownAsync(
        SparkApplicationContext context,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;
}

public sealed class SparkModuleContext(
    IServiceCollection services,
    Type startupModuleType)
{
    public IServiceCollection Services { get; } = services;

    public Type StartupModuleType { get; } = startupModuleType;
}

public sealed class SparkApplicationContext(
    IServiceProvider services,
    Type startupModuleType)
{
    public IServiceProvider Services { get; } = services;

    public Type StartupModuleType { get; } = startupModuleType;
}
