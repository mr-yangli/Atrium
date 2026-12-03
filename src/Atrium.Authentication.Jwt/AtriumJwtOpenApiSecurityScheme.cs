using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Atrium.Authentication.Jwt;

/// <summary>
/// Publishes the bearer security scheme that the framework actually validates.
/// </summary>
/// <remarks>
/// Declaring the scheme is what lets a documentation UI send a usable <c>Authorization</c> header;
/// pre-filling a token without a declared scheme would document an API that clients cannot authenticate
/// against. Only the scheme is contributed: which operations require it comes from endpoint metadata.
/// </remarks>
public sealed class AtriumJwtOpenApiSecurityScheme : IOpenApiDocumentTransformer
{
    /// <summary>Name the security scheme is registered under.</summary>
    public const string Name = "bearer";

    /// <inheritdoc />
    public Task TransformAsync(
        OpenApiDocument document,
        OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[Name] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            In = ParameterLocation.Header,
            Name = "Authorization",
            Description = "JWT issued by POST /api/auth/login; send it as a bearer token.",
        };

        return Task.CompletedTask;
    }
}
