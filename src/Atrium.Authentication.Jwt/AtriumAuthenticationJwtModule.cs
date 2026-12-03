using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Atrium.AspNetCore;
using Atrium.AspNetCore.Scalar.DependencyInjection;
using Atrium.Identity;
using Atrium.Modularity;
using Atrium.Security;

namespace Atrium.Authentication.Jwt;

/// <summary>
/// Registers JWT issuance, bearer validation, and the authentication endpoints.
/// </summary>
/// <remarks>
/// Keys are host configuration and are validated during startup, so an unset, short, or duplicated key
/// fails the host instead of producing tokens that another instance cannot validate.
/// </remarks>
[DependsOn(typeof(AtriumIdentityModule), typeof(AtriumAspNetCoreModule), typeof(AtriumSecurityModule))]
public sealed class AtriumAuthenticationJwtModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        var services = context.Services;
        services.AddOptions<AtriumJwtOptions>()
            .Validate(
                static options =>
                {
                    try
                    {
                        options.Validate();
                        return true;
                    }
                    catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
                    {
                        return false;
                    }
                },
                "AtriumJwtOptions needs an issuer, an audience, one active signing key of at least 32 bytes, and a short access token lifetime.")
            .ValidateOnStart();

        services.TryAddSingleton<IAtriumAccessTokenIssuer, AtriumAccessTokenIssuer>();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IAtriumAccessTokenIssuer>(static (target, issuer) =>
            {
                // Issued claim types stay as they arrived, and validation details stay server side.
                target.TokenValidationParameters = issuer.CreateValidationParameters();
                target.RequireHttpsMetadata = true;
                target.MapInboundClaims = false;
                target.IncludeErrorDetails = false;
                target.SaveToken = true;
            });
        services.TryAddScoped<IAtriumAuthApplicationService, AtriumAuthApplicationService>();

        // The documented security scheme must match what this module actually validates.
        services.AddAtriumOpenApiDocumentTransformer<AtriumJwtOpenApiSecurityScheme>();

        // The scheme must exist for the options configuration above to be applied by the handler.
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
    }

    /// <inheritdoc />
    public override ValueTask OnPreApplicationInitializationAsync(
        AtriumApplicationContext context,
        CancellationToken cancellationToken)
    {
        // Constructing the issuer validates the key material, so a bad deployment fails before traffic.
        using var scope = context.Services.CreateScope();
        _ = scope.ServiceProvider.GetRequiredService<IAtriumAccessTokenIssuer>();
        return ValueTask.CompletedTask;
    }
}
