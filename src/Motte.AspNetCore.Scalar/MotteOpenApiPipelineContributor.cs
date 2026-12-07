using Motte.AspNetCore.Scalar.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Motte.AspNetCore.Scalar;

/// <summary>
/// Maps the OpenAPI document and the Scalar UI according to the pipeline's <c>OpenApi</c> switch.
/// </summary>
/// <remarks>
/// Mapping endpoints rather than adding middleware, which is why nothing here wraps a request. In a
/// Development environment by default: a production deployment that wants the document publishes it
/// deliberately through <c>Motte:AspNetCore:OpenApi</c>.
/// </remarks>
public sealed class MotteOpenApiPipelineContributor : IMottePipelineContributor
{
    /// <inheritdoc />
    public int Order => MottePipelineOrder.OpenApi;

    /// <inheritdoc />
    public void Configure(MottePipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var mode = context.Options.OpenApi;
        if (mode == MotteOpenApiMode.Never
            || (mode == MotteOpenApiMode.Development
                && context.Services.GetService<IHostEnvironment>()?.IsDevelopment() != true))
        {
            return;
        }

        // The document the host (or the module) registered is the one mapped, so a host that named its
        // document differently does not get a UI pointing at a document that does not exist.
        var documentName = context.Services.GetService<MotteOpenApiAnchor>()?.DocumentName
            ?? MotteAspNetCoreScalarModule.DefaultDocumentName;
        context.MapEndpoints(endpoints => endpoints.MapMotteOpenApi(documentName));
    }
}
