using Atrium.Conventions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Atrium.Modularity;

/// <summary>
/// Runs the module lifecycle over a built provider: initialization in dependency order, shutdown in reverse.
/// </summary>
public sealed class AtriumApplication : IAsyncDisposable
{
    readonly IReadOnlyList<AtriumModule> _modules;
    readonly IServiceProvider _services;
    readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    bool _initializationStarted;
    bool _shutdown;

    /// <summary>Runs the module lifecycle over a built service provider: initialization in dependency order, shutdown in reverse. One instance exists per host, created by <c>AddAtriumApplication</c> and driven by a hosted service.</summary>
    internal AtriumApplication(
        IReadOnlyList<AtriumModule> modules,
        IServiceProvider services,
        Type startupModuleType)
    {
        _modules = modules;
        _services = services;
        StartupModuleType = startupModuleType;
    }

    /// <summary>Root module the graph was built from.</summary>
    public Type StartupModuleType { get; }

    /// <summary>Runs the three initialization phases across every module. Idempotent: a second call does nothing, because a host may be started once by the runtime and touched again by tests.</summary>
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

            LogComposition();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>Runs module shutdown in reverse dependency order, aggregating failures so one module's teardown cannot skip the rest.</summary>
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

    /// <summary>Shuts the application down if it was never shut down explicitly.</summary>
    public ValueTask DisposeAsync() => ShutdownAsync();

    /// <summary>
    /// Names the composition once at startup. "Which modules are actually in, and in what order" is then
    /// answerable from a debug log instead of a debugger, which is what §3.1 of the design asks of a host
    /// that must validate its module graph before serving.
    /// </summary>
    void LogComposition()
    {
        // Optional on purpose: a tool that composes modules over a bare container has no logging pipeline.
        var logger = _services.GetService<ILoggerFactory>()?.CreateLogger<AtriumApplication>();
        if (logger is null || !logger.IsEnabled(LogLevel.Debug))
        {
            return;
        }

        var registered = _services.GetService<AtriumConventionReport>()?.Registrations.Count ?? 0;
        logger.LogDebug(
            "Atrium application '{Root}' initialized {ModuleCount} module(s) in order: {Modules}. " +
            "The convention scan registered {Registered} service(s).",
            StartupModuleType.FullName,
            _modules.Count,
            string.Join(" -> ", _modules.Select(static module => module.GetType().Name)),
            registered);
    }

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
