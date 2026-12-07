using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Motte.Caching;
using Motte.Modularity;
using Motte.MultiTenancy;
using Motte.Security;

namespace Motte.Authorization;

/// <summary>
/// Registers permission definitions, the checker, grant providers, resource authorization, and the
/// bare-name policy provider.
/// </summary>
/// <remarks>
/// Grant providers need an <see cref="IPermissionGrantStore"/>; until the identity layer registers one, the
/// default store returns nothing and every permission check denies. The permission cache lifetime is read
/// from <c>Motte:Authorization</c>.
/// </remarks>
[DependsOn(
    typeof(MotteAuthorizationAbstractionsModule),
    typeof(MotteSecurityModule),
    typeof(MotteCachingModule),
    typeof(MotteMultiTenancyAbstractionsModule))]
public sealed class MotteAuthorizationModule : MotteModule
{
    /// <inheritdoc />
    public override void ConfigureServices(MotteModuleContext context)
    {
        var services = context.Services;
        context.Bind<MotteAuthorizationOptions>()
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
                "MotteAuthorizationOptions requires a positive CacheDuration.")
            .ValidateOnStart();

        services.TryAddSingleton<MottePermissionCache>();
        services.TryAddSingleton<IMottePermissionCache>(
            static provider => provider.GetRequiredService<MottePermissionCache>());
        services.TryAddSingleton<IMottePermissionCacheInvalidator>(
            static provider => provider.GetRequiredService<MottePermissionCache>());
        services.TryAddFrameworkDefault(
            ServiceDescriptor.Scoped<IPermissionGrantStore, EmptyPermissionGrantStore>());

        // A bare permission name must resolve to a policy without the host remembering one more line, so
        // the authorization pipeline is wired here rather than left to a call that can be forgotten. The
        // core registration is used because this package must also compose in a host without the ASP.NET
        // Core shared framework; a web host adds the middleware pieces itself.
        services.AddAuthorizationCore();
        services.AddMottePermissionPolicies();
    }
}
