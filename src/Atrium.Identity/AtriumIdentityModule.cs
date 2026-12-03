using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Atrium.Authorization;
using Atrium.Data;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.QuickSql;
using Atrium.Security;

namespace Atrium.Identity;

/// <summary>
/// Registers framework-owned accounts, roles, permission grants, and refresh tokens on QuickSql.
/// </summary>
[DependsOn(
    typeof(AtriumSecurityModule),
    typeof(AtriumDataModule),
    typeof(AtriumMultiTenancyAbstractionsModule),
    typeof(AtriumAuthorizationAbstractionsModule),
    typeof(AtriumQuickSqlModule))]
public sealed class AtriumIdentityModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        var services = context.Services;
        services.AddOptions<AtriumIdentityOptions>()
            .Validate(
                static options =>
                {
                    try
                    {
                        options.Validate();
                        return true;
                    }
                    catch (ArgumentException)
                    {
                        return false;
                    }
                },
                "AtriumIdentityOptions has an out-of-range password, lockout, worker, or refresh token setting.")
            .ValidateOnStart();

        services.TryAddSingleton<IAtriumPasswordHasher, AtriumPasswordHasher>();
        services.TryAddSingleton<IAtriumPasswordPolicy, AtriumPasswordPolicy>();
        services.TryAddScoped<AtriumIdentityDbContext>();
        services.TryAddScoped<IAtriumUserManager, AtriumUserManager>();
        services.TryAddScoped<IAtriumRoleManager, AtriumRoleManager>();
        services.TryAddScoped<IAtriumPermissionGrantManager, AtriumPermissionGrantManager>();
        services.TryAddScoped<IAtriumRefreshTokenService, AtriumRefreshTokenService>();
        // Module order decides who registers first, and the tenancy module's fail-closed default would
        // otherwise keep winning: replace so account data is what membership checks read.
        services.Replace(ServiceDescriptor.Scoped<ITenantMemberValidator, AtriumTenantMemberValidator>());
        services.AddSingleton<IQuickSqlSchemaContributor, AtriumIdentitySchemaContributor>();

        // Identity supplies the grant rows that the authorization providers read; the framework default
        // grants nothing, so replacing it is the point of registering this module.
        services.Replace(ServiceDescriptor.Scoped<IPermissionGrantStore, AtriumPermissionGrantStore>());
    }
}

/// <summary>Contributes the identity tables so structure sync sees them.</summary>
public sealed class AtriumIdentitySchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(global::QuickSql.QuickSqlOrm orm)
    {
        orm.Schemas.Contract<AtriumUser>();
        orm.Schemas.Contract<AtriumRole>();
        orm.Schemas.Contract<AtriumUserRole>();
        orm.Schemas.Contract<AtriumPermissionGrantRow>();
        orm.Schemas.Contract<AtriumRefreshToken>();
    }
}
