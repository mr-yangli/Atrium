using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Atrium.Conventions;

namespace Atrium.Modularity;

/// <summary>Composition entry point for an Atrium application.</summary>
public static class AtriumApplicationServiceCollectionExtensions
{
    /// <summary>
    /// Builds the module graph, runs every configuration phase, and then applies the convention scan.
    /// </summary>
    /// <remarks>
    /// Composing without a configuration is supported for hosts that configure every module in code; modules
    /// then register their options unbound. Use the overload taking <see cref="IConfiguration"/> when any
    /// module should read its settings from configuration.
    /// </remarks>
    /// <param name="services">The host's service collection.</param>
    /// <param name="configureDiscovery">
    /// Optional control over the scanned assemblies. A plugin host adds its plugin assemblies or replaces the
    /// set entirely; nothing in the framework needs that for the normal single-deployment case.
    /// </param>
    public static IServiceCollection AddAtriumApplication<TStartupModule>(
        this IServiceCollection services,
        Action<AtriumConventionDiscovery>? configureDiscovery = null)
        where TStartupModule : AtriumModule
        => AddAtriumApplication<TStartupModule>(services, null, configureDiscovery);

    /// <summary>
    /// Builds the module graph over the host configuration, so every module binds its own options from it.
    /// </summary>
    /// <param name="services">The host's service collection.</param>
    /// <param name="configuration">
    /// Host configuration, normally <c>builder.Configuration</c>. Modules read their <c>Atrium:*</c> sections
    /// from it, and it is registered for resolution when the collection does not already carry one.
    /// </param>
    /// <param name="configureDiscovery">Optional control over the scanned assemblies.</param>
    public static IServiceCollection AddAtriumApplication<TStartupModule>(
        this IServiceCollection services,
        IConfiguration? configuration,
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
        var moduleContext = new AtriumModuleContext(services, graph.StartupModuleType, configuration);

        // The clock comes first because modules resolve it while they configure. A host that wants another
        // clock registers its own, which TryAdd leaves alone; without this line every module that needs one
        // had to repeat the same default.
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        // A host builder registers its configuration only after the module phases ran, so it is offered here
        // for the bare-container case (tools, tests) where nothing else would supply one.
        if (configuration is not null && services.All(descriptor => descriptor.ServiceType != typeof(IConfiguration)))
        {
            services.AddSingleton(configuration);
        }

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
