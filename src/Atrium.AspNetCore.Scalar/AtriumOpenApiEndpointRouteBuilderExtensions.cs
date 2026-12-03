using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Scalar.AspNetCore;

namespace Atrium.AspNetCore.Scalar;

/// <summary>Maps OpenAPI JSON and the Scalar API reference for Atrium endpoints.</summary>
public static class AtriumOpenApiEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps the named OpenAPI document and a Scalar UI that consumes that document.
    /// Call after mapping the module endpoints that should appear in the document.
    /// Map this method conditionally when the document or UI should not be exposed in production.
    /// </summary>
    /// <param name="endpoints">The endpoint route builder.</param>
    /// <param name="documentName">The OpenAPI document name registered with AddAtriumOpenApi.</param>
    /// <param name="openApiRoutePattern">The route pattern serving the OpenAPI JSON document.</param>
    /// <param name="scalarRoutePrefix">The route where the Scalar UI is hosted.</param>
    /// <param name="title">The title displayed by the Scalar UI.</param>
    /// <param name="configureScalar">Optional Scalar configuration.</param>
    /// <returns>The same endpoint route builder for chaining.</returns>
    public static IEndpointRouteBuilder MapAtriumOpenApi(
        this IEndpointRouteBuilder endpoints,
        string documentName = "v1",
        string openApiRoutePattern = "/openapi/{documentName}.json",
        string scalarRoutePrefix = "/scalar",
        string title = "Atrium API Reference",
        Action<ScalarOptions>? configureScalar = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentName);
        ArgumentException.ThrowIfNullOrWhiteSpace(openApiRoutePattern);
        ArgumentException.ThrowIfNullOrWhiteSpace(scalarRoutePrefix);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        endpoints.MapOpenApi(openApiRoutePattern);
        endpoints.MapScalarApiReference(
            scalarRoutePrefix,
            options =>
            {
                options
                    .WithTitle(title)
                    .WithOpenApiRoutePattern(openApiRoutePattern)
                    .DisableAgent()
                    .AddDocument(documentName, title, openApiRoutePattern, isDefault: true);
                configureScalar?.Invoke(options);
            });
        return endpoints;
    }
}
