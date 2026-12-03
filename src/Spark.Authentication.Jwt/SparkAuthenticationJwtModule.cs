using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Spark.AspNetCore;
using Spark.AspNetCore.Scalar.DependencyInjection;
using Spark.Identity;
using Spark.Modularity;
using Spark.Security;

namespace Spark.Authentication.Jwt;

/// <summary>
/// Registers JWT issuance, bearer validation, and the authentication endpoints.
/// </summary>
/// <remarks>
/// Keys are host configuration and are validated during startup, so an unset, short, or duplicated key
/// fails the host instead of producing tokens that another instance cannot validate.
/// </remarks>
[DependsOn(typeof(SparkIdentityModule), typeof(SparkAspNetCoreModule), typeof(SparkSecurityModule))]
public sealed class SparkAuthenticationJwtModule : SparkModule
{
    /// <inheritdoc />
    public override void ConfigureServices(SparkModuleContext context)
    {
        var services = context.Services;
        services.AddOptions<SparkJwtOptions>()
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
                "SparkJwtOptions needs an issuer, an audience, one active signing key of at least 32 bytes, and a short access token lifetime.")
            .ValidateOnStart();

        services.TryAddSingleton<ISparkAccessTokenIssuer, SparkAccessTokenIssuer>();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<ISparkAccessTokenIssuer>(static (target, issuer) =>
            {
                // Issued claim types stay as they arrived, and validation details stay server side.
                target.TokenValidationParameters = issuer.CreateValidationParameters();
                target.RequireHttpsMetadata = true;
                target.MapInboundClaims = false;
                target.IncludeErrorDetails = false;
                target.SaveToken = true;
            });
        services.TryAddScoped<ISparkAuthApplicationService, SparkAuthApplicationService>();

        // The documented security scheme must match what this module actually validates.
        services.AddSparkOpenApiDocumentTransformer<SparkJwtOpenApiSecurityScheme>();

        // The scheme must exist for the options configuration above to be applied by the handler.
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
    }

    /// <inheritdoc />
    public override ValueTask OnPreApplicationInitializationAsync(
        SparkApplicationContext context,
        CancellationToken cancellationToken)
    {
        // Constructing the issuer validates the key material, so a bad deployment fails before traffic.
        using var scope = context.Services.CreateScope();
        _ = scope.ServiceProvider.GetRequiredService<ISparkAccessTokenIssuer>();
        return ValueTask.CompletedTask;
    }
}
