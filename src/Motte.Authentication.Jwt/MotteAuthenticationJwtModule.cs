using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Motte.AspNetCore;
using Motte.AspNetCore.Scalar.DependencyInjection;
using Motte.Identity;
using Motte.Modularity;
using Motte.Security;

namespace Motte.Authentication.Jwt;

/// <summary>
/// Registers JWT issuance, bearer validation, and the authentication endpoints.
/// </summary>
/// <remarks>
/// Keys are host configuration and are validated during startup, so an unset, short, or duplicated key
/// fails the host instead of producing tokens that another instance cannot validate. Issuer, audience,
/// lifetimes, and signing keys are read from <c>Motte:Jwt</c>; the key material itself belongs in a
/// protected source such as user secrets or a secret store, never in a committed file.
/// </remarks>
[DependsOn(typeof(MotteIdentityModule), typeof(MotteAspNetCoreModule), typeof(MotteSecurityModule))]
public sealed class MotteAuthenticationJwtModule : MotteModule
{
    /// <inheritdoc />
    public override void ConfigureServices(MotteModuleContext context)
    {
        var services = context.Services;
        context.Bind<MotteJwtOptions>()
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
                "MotteJwtOptions needs an issuer, an audience, one active signing key of at least 32 bytes, and a short access token lifetime.")
            .ValidateOnStart();

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IMotteAccessTokenIssuer>(static (target, issuer) =>
            {
                // Issued claim types stay as they arrived, and validation details stay server side.
                target.TokenValidationParameters = issuer.CreateValidationParameters();
                target.RequireHttpsMetadata = true;
                target.MapInboundClaims = false;
                target.IncludeErrorDetails = false;
                target.SaveToken = true;
            });

        // The documented security scheme must match what this module actually validates.
        services.AddMotteOpenApiDocumentTransformer<MotteJwtOpenApiSecurityScheme>();

        // The scheme must exist for the options configuration above to be applied by the handler.
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
    }

    /// <inheritdoc />
    public override ValueTask OnPreApplicationInitializationAsync(
        MotteApplicationContext context,
        CancellationToken cancellationToken)
    {
        // Constructing the issuer validates the key material, so a bad deployment fails before traffic.
        using var scope = context.Services.CreateScope();
        _ = scope.ServiceProvider.GetRequiredService<IMotteAccessTokenIssuer>();
        return ValueTask.CompletedTask;
    }
}
