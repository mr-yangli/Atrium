using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Atrium.Modularity;

public sealed class AtriumApplication : IAsyncDisposable
{
    readonly IReadOnlyList<AtriumModule> _modules;
    readonly IServiceProvider _services;
    readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    bool _initializationStarted;
    bool _shutdown;

    internal AtriumApplication(
        IReadOnlyList<AtriumModule> modules,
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
                throw new InvalidOperationException("A shut down Atrium application cannot be initialized.");
            }

            if (_initializationStarted)
            {
                throw new InvalidOperationException("Atrium application initialization has already started.");
            }

            _initializationStarted = true;
            var context = new AtriumApplicationContext(_services, StartupModuleType);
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

            var context = new AtriumApplicationContext(_services, StartupModuleType);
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
                    (failures ??= []).Add(new AtriumModuleException(
                        $"Module '{_modules[index].GetType().FullName}' failed during shutdown.",
                        exception));
                }
            }

            if (failures is not null)
            {
                throw new AggregateException("One or more Atrium modules failed during shutdown.", failures);
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public ValueTask DisposeAsync() => ShutdownAsync();

    async ValueTask InvokeLifecycleAsync(
        Func<AtriumModule, ValueTask> callback,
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

                throw new AtriumModuleException(
                    $"Module '{module.GetType().FullName}' failed during {phase}.",
                    exception);
            }
        }
    }
}

public static class AtriumApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddAtriumApplication<TStartupModule>(this IServiceCollection services)
        where TStartupModule : AtriumModule
    {
        ArgumentNullException.ThrowIfNull(services);

        if (services.Any(descriptor => descriptor.ServiceType == typeof(AtriumApplication)))
        {
            throw new AtriumModuleException("A Atrium application has already been registered in this service collection.");
        }

        var graph = AtriumModuleGraph.Create<TStartupModule>();
        var modules = graph.ModuleTypes
            .Select(CreateModule)
            .ToArray();
        var moduleContext = new AtriumModuleContext(services, graph.StartupModuleType);

        // Keep each module instance for runtime callbacks, and complete each configuration phase
        // across the graph before starting the next phase.
        InvokeConfiguration(modules, module => module.PreConfigureServices(moduleContext), "pre-configuration");
        InvokeConfiguration(modules, module => module.ConfigureServices(moduleContext), "configuration");
        InvokeConfiguration(modules, module => module.PostConfigureServices(moduleContext), "post-configuration");

        services.AddSingleton(serviceProvider =>
            new AtriumApplication(modules, serviceProvider, graph.StartupModuleType));
        services.AddSingleton<IHostedService, AtriumApplicationHostedService>();
        return services;
    }

    static AtriumModule CreateModule(Type moduleType)
    {
        try
        {
            return (AtriumModule)(Activator.CreateInstance(moduleType)
                ?? throw new AtriumModuleException($"Could not create module '{moduleType.FullName}'."));
        }
        catch (Exception exception) when (exception is not AtriumModuleException)
        {
            throw new AtriumModuleException(
                $"Module '{moduleType.FullName}' must have an accessible parameterless constructor.",
                exception);
        }
    }

    static void InvokeConfiguration(
        IReadOnlyList<AtriumModule> modules,
        Action<AtriumModule> callback,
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
                throw new AtriumModuleException(
                    $"Module '{module.GetType().FullName}' failed during {phase}.",
                    exception);
            }
        }
    }
}
