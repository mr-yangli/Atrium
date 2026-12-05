using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Atrium.AspNetCore;

/// <summary>What a contributor may do while the pipeline is being built.</summary>
public sealed class AtriumPipelineContext
{
    readonly IServiceProviderIsService _isService;

    /// <summary>Creates the context handed to each contributor.</summary>
    /// <param name="application">The pipeline being built.</param>
    /// <param name="options">Resolved pipeline switches.</param>
    /// <param name="services">A composition scope over the application's services.</param>
    public AtriumPipelineContext(
        IApplicationBuilder application,
        AtriumAspNetCoreOptions options,
        IServiceProvider services)
    {
        Application = application ?? throw new ArgumentNullException(nameof(application));
        Options = options ?? throw new ArgumentNullException(nameof(options));
        Services = services ?? throw new ArgumentNullException(nameof(services));
        _isService = services.GetRequiredService<IServiceProviderIsService>();
    }

    /// <summary>The pipeline being built.</summary>
    public IApplicationBuilder Application { get; }

    /// <summary>Resolved pipeline switches.</summary>
    public AtriumAspNetCoreOptions Options { get; }

    /// <summary>A composition scope over the application's services, disposed when composition ends.</summary>
    public IServiceProvider Services { get; }

    /// <summary>Endpoints contributors asked to map, applied by the pipeline once every contributor ran.</summary>
    internal List<Action<IEndpointRouteBuilder>> EndpointMappings { get; } = [];

    /// <summary>
    /// Resolves the effective value of a tri-state switch for a feature the host may not have wired.
    /// </summary>
    /// <param name="choice">The switch from <see cref="Options"/>.</param>
    /// <param name="requiredService">
    /// The service whose presence means the host opted in, such as a store or provider that only the
    /// feature's own package registers.
    /// </param>
    public bool IsEnabled(bool? choice, Type requiredService)
    {
        ArgumentNullException.ThrowIfNull(requiredService);
        return AtriumAspNetCoreOptions.IsEnabled(choice, _isService.IsService(requiredService));
    }

    /// <summary>
    /// Asks the pipeline to map endpoints, for a contributor whose feature is a document or a UI rather
    /// than middleware.
    /// </summary>
    /// <remarks>
    /// Deferred to the end of composition because a mapping is only valid against an endpoint route
    /// builder, which a <c>WebApplication</c> is but a bare <c>IApplicationBuilder</c> is not. The pipeline
    /// reports that case once, instead of each contributor repeating the check.
    /// </remarks>
    /// <param name="mapping">The mapping to apply.</param>
    public void MapEndpoints(Action<IEndpointRouteBuilder> mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        EndpointMappings.Add(mapping);
    }
}
