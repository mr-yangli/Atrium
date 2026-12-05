using Atrium.AspNetCore.Scalar.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Atrium.AspNetCore.Scalar;

/// <summary>
/// Maps the OpenAPI document and the Scalar UI according to the pipeline's <c>OpenApi</c> switch.
/// </summary>
/// <remarks>
/// Mapping endpoints rather than adding middleware, which is why nothing here wraps a request. In a
/// Development environment by default: a production deployment that wants the document publishes it
/// deliberately through <c>Atrium:AspNetCore:OpenApi</c>.
/// </remarks>
public sealed class AtriumOpenApiPipelineContributor : IAtriumPipelineContributor
{
    /// <inheritdoc />
    public int Order => AtriumPipelineOrder.OpenApi;

    /// <inheritdoc />
    public void Configure(AtriumPipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var mode = context.Options.OpenApi;
        if (mode == AtriumOpenApiMode.Never
            || (mode == AtriumOpenApiMode.Development
                && context.Services.GetService<IHostEnvironment>()?.IsDevelopment() != true))
        {
            return;
        }

        // The document the host (or the module) registered is the one mapped, so a host that named its
        // document differently does not get a UI pointing at a document that does not exist.
        var documentName = context.Services.GetService<AtriumOpenApiAnchor>()?.DocumentName
            ?? AtriumAspNetCoreScalarModule.DefaultDocumentName;
        context.MapEndpoints(endpoints => endpoints.MapAtriumOpenApi(documentName));
    }
}
