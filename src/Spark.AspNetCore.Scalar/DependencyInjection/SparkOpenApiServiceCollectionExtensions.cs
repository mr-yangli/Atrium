using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;

namespace Spark.AspNetCore.Scalar.DependencyInjection;

/// <summary>Registers a shared OpenAPI document for endpoints contributed by Spark modules.</summary>
public static class SparkOpenApiServiceCollectionExtensions
{
    /// <summary>
    /// Registers ASP.NET Core OpenAPI generation. Endpoints from all mapped modules are included
    /// in the same document unless a document group filters them.
    /// </summary>
    /// <param name="services">The service collection to update.</param>
    /// <param name="documentName">The named OpenAPI document to generate.</param>
    /// <param name="configure">Optional ASP.NET Core OpenAPI document configuration.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddSparkOpenApi(
        this IServiceCollection services,
        string documentName = "v1",
        Action<OpenApiOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentName);

        services.AddOpenApi(documentName, configure ?? (static _ => { }));
        return services;
    }

    /// <summary>
    /// Registers a document transformer contributed by a module for a named Spark OpenAPI document.
    /// Call this in addition to <see cref="AddSparkOpenApi(IServiceCollection, string, Action{OpenApiOptions}?)"/>.
    /// </summary>
    /// <typeparam name="TTransformer">The module's OpenAPI document transformer.</typeparam>
    /// <param name="services">The service collection to update.</param>
    /// <param name="documentName">The document name to which the transformer applies.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddSparkOpenApiDocumentTransformer<TTransformer>(
        this IServiceCollection services,
        string documentName = "v1")
        where TTransformer : class, IOpenApiDocumentTransformer
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentName);

        services.AddTransient<TTransformer>();
        services.Configure<OpenApiOptions>(
            documentName,
            options => options.AddDocumentTransformer<TTransformer>());
        return services;
    }
}
