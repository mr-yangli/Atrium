using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Motte.Authorization;
using Motte.Data;
using Motte.Modularity;
using Motte.MultiTenancy;
using Motte.QuickSql;
using Motte.Security;

namespace Motte.Identity;

/// <summary>
/// Registers framework-owned accounts, roles, permission grants, and refresh tokens on QuickSql.
/// </summary>
[DependsOn(
    typeof(MotteSecurityModule),
    typeof(MotteDataModule),
    typeof(MotteMultiTenancyAbstractionsModule),
    typeof(MotteAuthorizationAbstractionsModule),
    typeof(MotteQuickSqlModule))]
public sealed class MotteIdentityModule : MotteModule
{
    /// <inheritdoc />
    public override void ConfigureServices(MotteModuleContext context)
    {
        var services = context.Services;
        // Password policy, lockout, and refresh-token lifetime are deployment choices, so they are read
        // from Motte:Identity rather than fixed by the code that happens to register this module.
        context.Bind<MotteIdentityOptions>()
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
                "MotteIdentityOptions has an out-of-range password, lockout, worker, or refresh token setting.")
            .ValidateOnStart();

        // Module order decides who registers first, and the tenancy module's fail-closed default would
        // otherwise keep winning, so this replaces it — but only a framework default. A host that supplied
        // its own membership check or grant store keeps it: that choice is the deployment speaking.
        services.ReplaceFrameworkDefault(
            ServiceDescriptor.Scoped<ITenantMemberValidator, MotteTenantMemberValidator>());
        services.ReplaceFrameworkDefault(
            ServiceDescriptor.Scoped<IPermissionGrantStore, MottePermissionGrantStore>());
    }
}
