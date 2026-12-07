using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Motte.AspNetCore;

/// <summary>Pipeline composition for the HTTP layer.</summary>
public static class MottePipelineApplicationBuilderExtensions
{
    /// <summary>
    /// Builds the request pipeline in the documented order, adding each piece of middleware the host has
    /// the services for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the one line a host writes in place of a hand-ordered list of <c>Use...</c> calls. Every
    /// package that ships middleware contributes its step through <see cref="IMottePipelineContributor"/>,
    /// so adding a module to the graph adds its middleware without a matching pipeline edit, and no step
    /// can end up out of the order the security model assumes.
    /// </para>
    /// <para>
    /// Endpoints are mapped afterwards as usual (<c>Map...ApplicationEndpoints()</c>). With
    /// <c>WebApplication</c> that is all it takes; a host built on <see cref="IApplicationBuilder"/> directly
    /// adds <c>UseEndpoints</c> itself.
    /// </para>
    /// </remarks>
    /// <param name="application">The application builder.</param>
    /// <param name="configure">Optional switches applied after the <c>Motte:AspNetCore</c> section is bound.</param>
    /// <returns>The same application builder.</returns>
    public static IApplicationBuilder UseMottePipeline(
        this IApplicationBuilder application,
        Action<MotteAspNetCoreOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(application);

        var services = application.ApplicationServices;
        var options = services.GetService<IOptions<MotteAspNetCoreOptions>>()?.Value ?? new MotteAspNetCoreOptions();
        configure?.Invoke(options);

        // Before routing, so a failure in one of the front-of-pipeline components also answers with an envelope.
        if (options.UseOuterExceptionHandler)
        {
            application.UseMotteExceptionHandler();
        }

        if (options.UseRouting)
        {
            application.UseRouting();
        }

        // A scope, so a contributor resolved as scoped is disposed with the composition instead of
        // leaking out of the root provider.
        using var scope = services.CreateScope();
        var context = new MottePipelineContext(application, options, scope.ServiceProvider);
        var contributors = scope.ServiceProvider.GetServices<IMottePipelineContributor>().ToArray();
        if (contributors.Length == 0)
        {
            // No module composition, or a host that switched the convention scan off. The framework's own
            // steps are stateless, so they can simply be constructed; only optional packages would be missed,
            // and those are exactly the ones such a host did not compose.
            contributors =
            [
                new ForwardedHeadersPipelineContributor(),
                new CorrelationPipelineContributor(),
                new AuthenticationPipelineContributor(),
                new TenantResolutionPipelineContributor(),
                new AuthorizationPipelineContributor(),
                new RateLimitingPipelineContributor(),
                new IdempotencyPipelineContributor(),
                new ExceptionHandlerPipelineContributor(),
            ];
        }

        if (contributors.Length > 0)
        {
            WarnOnUndiscoveredFeatures(services, contributors);
        }

        // OrderBy is stable, so two contributors sharing a position keep registration order.
        foreach (var contributor in contributors.OrderBy(static contributor => contributor.Order))
        {
            contributor.Configure(context);
        }

        if (context.Unavailable is { Count: > 0 } notes)
        {
            services.GetService<ILogger<MottePipelineContext>>()?.LogWarning(
                "The pipeline is missing steps the host has services for: {Notes}.",
                string.Join("; ", notes));
        }

        MapContributedEndpoints(application, context);
        return application;
    }

    /// <summary>
    /// Says so when a package is composed whose middleware the pipeline did not receive.
    /// </summary>
    /// <remarks>
    /// A missing step here is invisible from the outside: an audit table that simply stays empty, or a
    /// client that gets plaintext where the host configured encryption. It happens when the convention scan
    /// was switched off or could not load a satellite assembly, both of which leave the rest of the pipeline
    /// working normally, so the absence is reported rather than discovered during an incident.
    /// </remarks>
    static void WarnOnUndiscoveredFeatures(
        IServiceProvider services,
        IMottePipelineContributor[] contributors)
    {
        var logger = services.GetService<Microsoft.Extensions.Logging.ILogger<MottePipelineContext>>();
        if (logger is null)
        {
            return;
        }

        var isService = services.GetRequiredService<IServiceProviderIsService>();
        var orders = contributors.Select(static contributor => contributor.Order).ToHashSet();

        // Named rather than referenced: Motte.AspNetCore must not gain a compile-time dependency on the
        // satellite packages whose absence it is reporting, which is the reason they are separate packages.
        // A satellite assembly that is not loaded simply has no type to find, so nothing is warned about.
        foreach (var (order, assemblyQualifiedName, name) in new[]
                 {
                     (MottePipelineOrder.AuditLogging, "Motte.AuditLogging.IMotteAuditLogWriter, Motte.AuditLogging", "Audit logging"),
                     (MottePipelineOrder.PayloadProtection, "Motte.AspNetCore.Crypto.IMottePayloadKeyProvider, Motte.AspNetCore.Crypto", "Payload protection"),
                 })
        {
            if (orders.Contains(order))
            {
                continue;
            }

            var marker = Type.GetType(assemblyQualifiedName, throwOnError: false);
            if (marker is not null && isService.IsService(marker))
            {
                logger.LogWarning(
                    "{Feature} is registered but no pipeline contributor asked to add it, so it will not run. " +
                    "This happens when the convention scan is disabled or its assembly could not be loaded.",
                    name);
            }
        }
    }

    static void MapContributedEndpoints(IApplicationBuilder application, MottePipelineContext context)
    {
        if (context.EndpointMappings.Count == 0)
        {
            return;
        }

        if (application is not IEndpointRouteBuilder endpoints)
        {
            // Named so the fix is obvious: this host composes its own endpoint routing.
            throw new InvalidOperationException(
                "A pipeline contributor asked to map endpoints, which needs an application builder that is also an " +
                "IEndpointRouteBuilder, such as WebApplication. Map those endpoints from UseEndpoints instead.");
        }

        foreach (var mapping in context.EndpointMappings)
        {
            mapping(endpoints);
        }
    }
}
