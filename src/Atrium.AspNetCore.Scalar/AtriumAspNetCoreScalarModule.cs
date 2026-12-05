using Atrium.AspNetCore.Scalar.DependencyInjection;
using Atrium.Modularity;

namespace Atrium.AspNetCore.Scalar;

/// <summary>
/// Registers the shared OpenAPI document and maps it, with the Scalar UI, in the pipeline.
/// </summary>
/// <remarks>
/// Adding this module to the graph is the whole setup: the document is registered here, the pipeline
/// contributor maps it under the <c>Atrium:AspNetCore:OpenApi</c> switch, and every module's transformer
/// (the JWT security scheme, for one) lands in the same document. A host with several documents or a
/// custom layout calls <see cref="AtriumOpenApiServiceCollectionExtensions"/> and
/// <see cref="AtriumOpenApiEndpointRouteBuilderExtensions"/> itself instead; a document the host already
/// registered is left exactly as it is.
/// </remarks>
[DependsOn(typeof(AtriumAspNetCoreModule))]
public sealed class AtriumAspNetCoreScalarModule : AtriumModule
{
    /// <summary>Document name registered when the host did not name one.</summary>
    public const string DefaultDocumentName = "v1";

    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
        => context.Services.AddAtriumOpenApi(DefaultDocumentName);
}
