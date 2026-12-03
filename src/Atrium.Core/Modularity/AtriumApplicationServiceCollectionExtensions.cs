using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Atrium.Conventions;

namespace Atrium.Modularity;

/// <summary>Composition entry point for an Atrium application.</summary>
public static class AtriumApplicationServiceCollectionExtensions
{
    /// <summary>
    /// Builds the module graph, runs every configuration phase, and then applies the convention scan.
    /// </summary>
    /// <param name="services">The host's service collection.</param>
    /// <param name="configureDiscovery">
    /// Optional control over the scanned assemblies. A plugin host adds its plugin assemblies or replaces the
    /// set entirely; nothing in the framework needs that for the normal single-deployment case.
    /// </param>
    public static IServiceCollection AddAtriumApplication<TStartupModule>(
        this IServiceCollection services,
        Action<AtriumConventionDiscovery>? configureDiscovery = null)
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

        // Scanning last means an explicit line from a module or the host is already present and wins.
        var discovery = new AtriumConventionDiscovery();
        configureDiscovery?.Invoke(discovery);
        services.AddSingleton(AtriumConventionScanner.Register(services, typeof(TStartupModule).Assembly, discovery));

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
