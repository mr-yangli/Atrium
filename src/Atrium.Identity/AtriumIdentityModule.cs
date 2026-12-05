using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
        // Password policy, lockout, and refresh-token lifetime are deployment choices, so they are read
        // from Atrium:Identity rather than fixed by the code that happens to register this module.
        context.Bind<AtriumIdentityOptions>()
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

        // Module order decides who registers first, and the tenancy module's fail-closed default would
        // otherwise keep winning, so this replaces it — but only a framework default. A host that supplied
        // its own membership check or grant store keeps it: that choice is the deployment speaking.
        services.ReplaceFrameworkDefault(
            ServiceDescriptor.Scoped<ITenantMemberValidator, AtriumTenantMemberValidator>());
        services.ReplaceFrameworkDefault(
            ServiceDescriptor.Scoped<IPermissionGrantStore, AtriumPermissionGrantStore>());
    }
}
