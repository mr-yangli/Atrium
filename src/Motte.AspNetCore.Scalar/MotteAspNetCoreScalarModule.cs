using Motte.AspNetCore.Scalar.DependencyInjection;
using Motte.Modularity;

namespace Motte.AspNetCore.Scalar;

/// <summary>
/// Registers the shared OpenAPI document and maps it, with the Scalar UI, in the pipeline.
/// </summary>
/// <remarks>
/// Adding this module to the graph is the whole setup: the document is registered here, the pipeline
/// contributor maps it under the <c>Motte:AspNetCore:OpenApi</c> switch, and every module's transformer
/// (the JWT security scheme, for one) lands in the same document. A host with several documents or a
/// custom layout calls <see cref="MotteOpenApiServiceCollectionExtensions"/> and
/// <see cref="MotteOpenApiEndpointRouteBuilderExtensions"/> itself instead; a document the host already
/// registered is left exactly as it is.
/// </remarks>
[DependsOn(typeof(MotteAspNetCoreModule))]
public sealed class MotteAspNetCoreScalarModule : MotteModule
{
    /// <summary>Document name registered when the host did not name one.</summary>
    public const string DefaultDocumentName = "v1";

    /// <inheritdoc />
    public override void ConfigureServices(MotteModuleContext context)
        => context.Services.AddMotteOpenApi(DefaultDocumentName);
}
