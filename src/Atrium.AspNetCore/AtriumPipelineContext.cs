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
    /// Whether a service can actually be built in this host, not merely declared.
    /// </summary>
    /// <remarks>
    /// Registration and resolvability are different facts. A package that is referenced has its services
    /// registered by the convention scan, and a service whose own dependency is absent then fails at
    /// resolution time — which for a middleware step means every request fails rather than the composition.
    /// Probing here moves that to startup, where it belongs.
    /// </remarks>
    /// <param name="serviceType">The service the step needs.</param>
    public bool IsResolvable(Type serviceType)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        if (!_isService.IsService(serviceType))
        {
            return false;
        }

        try
        {
            using var probe = Services.CreateScope();
            probe.ServiceProvider.GetService(serviceType);
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            // A dependency chain that cannot be satisfied. Reported by the caller, because only the caller
            // knows whether the host asked for this feature or merely has its assembly on the path.
            return false;
        }
    }

    /// <summary>
    /// Records that a feature the host did not explicitly request is not running, and why.
    /// </summary>
    /// <remarks>
    /// The absence of a middleware step is otherwise invisible: an audit table that stays empty, a client
    /// that gets plaintext. One log line at composition time is what turns that into a startup fact.
    /// </remarks>
    /// <param name="feature">What the operator would recognize, such as "audit logging".</param>
    /// <param name="reason">Why it is not running.</param>
    public void NoteUnavailable(string feature, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(feature);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        unavailable ??= [];
        unavailable.Add($"{feature}: {reason}");
    }

    internal List<string>? Unavailable => unavailable;

    List<string>? unavailable;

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
