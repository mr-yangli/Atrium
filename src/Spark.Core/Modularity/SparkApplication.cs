using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Spark.Modularity;

public sealed class SparkApplication : IAsyncDisposable
{
    readonly IReadOnlyList<SparkModule> _modules;
    readonly IServiceProvider _services;
    readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    bool _initializationStarted;
    bool _shutdown;

    internal SparkApplication(
        IReadOnlyList<SparkModule> modules,
        IServiceProvider services,
        Type startupModuleType)
    {
        _modules = modules;
        _services = services;
        StartupModuleType = startupModuleType;
    }

    public Type StartupModuleType { get; }

    public async ValueTask InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_shutdown)
            {
                throw new InvalidOperationException("A shut down Spark application cannot be initialized.");
            }

            if (_initializationStarted)
            {
                throw new InvalidOperationException("Spark application initialization has already started.");
            }

            _initializationStarted = true;
            var context = new SparkApplicationContext(_services, StartupModuleType);
            await InvokeLifecycleAsync(
                module => module.OnPreApplicationInitializationAsync(context, cancellationToken),
                "pre-initialization",
                cancellationToken).ConfigureAwait(false);
            await InvokeLifecycleAsync(
                module => module.OnApplicationInitializationAsync(context, cancellationToken),
                "initialization",
                cancellationToken).ConfigureAwait(false);
            await InvokeLifecycleAsync(
                module => module.OnPostApplicationInitializationAsync(context, cancellationToken),
                "post-initialization",
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async ValueTask ShutdownAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_shutdown)
            {
                return;
            }

            _shutdown = true;
            if (!_initializationStarted)
            {
                return;
            }

            var context = new SparkApplicationContext(_services, StartupModuleType);
            List<Exception>? failures = null;

            // Dependents are stopped before the modules they depend on.
            for (var index = _modules.Count - 1; index >= 0; index--)
            {
                try
                {
                    await _modules[index]
                        .OnApplicationShutdownAsync(context, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    (failures ??= []).Add(new SparkModuleException(
                        $"Module '{_modules[index].GetType().FullName}' failed during shutdown.",
                        exception));
                }
            }

            if (failures is not null)
            {
                throw new AggregateException("One or more Spark modules failed during shutdown.", failures);
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public ValueTask DisposeAsync() => ShutdownAsync();

    async ValueTask InvokeLifecycleAsync(
        Func<SparkModule, ValueTask> callback,
        string phase,
        CancellationToken cancellationToken)
    {
        foreach (var module in _modules)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await callback(module).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                throw new SparkModuleException(
                    $"Module '{module.GetType().FullName}' failed during {phase}.",
                    exception);
            }
        }
    }
}

public static class SparkApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddSparkApplication<TStartupModule>(this IServiceCollection services)
        where TStartupModule : SparkModule
    {
        ArgumentNullException.ThrowIfNull(services);

        if (services.Any(descriptor => descriptor.ServiceType == typeof(SparkApplication)))
        {
            throw new SparkModuleException("A Spark application has already been registered in this service collection.");
        }

        var graph = SparkModuleGraph.Create<TStartupModule>();
        var modules = graph.ModuleTypes
            .Select(CreateModule)
            .ToArray();
        var moduleContext = new SparkModuleContext(services, graph.StartupModuleType);

        // Keep each module instance for runtime callbacks, and complete each configuration phase
        // across the graph before starting the next phase.
        InvokeConfiguration(modules, module => module.PreConfigureServices(moduleContext), "pre-configuration");
        InvokeConfiguration(modules, module => module.ConfigureServices(moduleContext), "configuration");
        InvokeConfiguration(modules, module => module.PostConfigureServices(moduleContext), "post-configuration");

        services.AddSingleton(serviceProvider =>
            new SparkApplication(modules, serviceProvider, graph.StartupModuleType));
        services.AddSingleton<IHostedService, SparkApplicationHostedService>();
        return services;
    }

    static SparkModule CreateModule(Type moduleType)
    {
        try
        {
            return (SparkModule)(Activator.CreateInstance(moduleType)
                ?? throw new SparkModuleException($"Could not create module '{moduleType.FullName}'."));
        }
        catch (Exception exception) when (exception is not SparkModuleException)
        {
            throw new SparkModuleException(
                $"Module '{moduleType.FullName}' must have an accessible parameterless constructor.",
                exception);
        }
    }

    static void InvokeConfiguration(
        IReadOnlyList<SparkModule> modules,
        Action<SparkModule> callback,
        string phase)
    {
        foreach (var module in modules)
        {
            try
            {
                callback(module);
            }
            catch (Exception exception)
            {
                throw new SparkModuleException(
                    $"Module '{module.GetType().FullName}' failed during {phase}.",
                    exception);
            }
        }
    }
}
