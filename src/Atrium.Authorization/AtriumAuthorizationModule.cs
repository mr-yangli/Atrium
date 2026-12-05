using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Atrium.Caching;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>
/// Registers permission definitions, the checker, grant providers, resource authorization, and the
/// bare-name policy provider.
/// </summary>
/// <remarks>
/// Grant providers need an <see cref="IPermissionGrantStore"/>; until the identity layer registers one, the
/// default store returns nothing and every permission check denies. The permission cache lifetime is read
/// from <c>Atrium:Authorization</c>.
/// </remarks>
[DependsOn(
    typeof(AtriumAuthorizationAbstractionsModule),
    typeof(AtriumSecurityModule),
    typeof(AtriumCachingModule),
    typeof(AtriumMultiTenancyAbstractionsModule))]
public sealed class AtriumAuthorizationModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        var services = context.Services;
        context.Bind<AtriumAuthorizationOptions>()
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
                "AtriumAuthorizationOptions requires a positive CacheDuration.")
            .ValidateOnStart();

        services.TryAddSingleton<AtriumPermissionCache>();
        services.TryAddSingleton<IAtriumPermissionCache>(
            static provider => provider.GetRequiredService<AtriumPermissionCache>());
        services.TryAddSingleton<IAtriumPermissionCacheInvalidator>(
            static provider => provider.GetRequiredService<AtriumPermissionCache>());
        services.TryAddFrameworkDefault(
            ServiceDescriptor.Scoped<IPermissionGrantStore, EmptyPermissionGrantStore>());

        // A bare permission name must resolve to a policy without the host remembering one more line, so
        // the authorization pipeline is wired here rather than left to a call that can be forgotten. The
        // core registration is used because this package must also compose in a host without the ASP.NET
        // Core shared framework; a web host adds the middleware pieces itself.
        services.AddAuthorizationCore();
        services.AddAtriumPermissionPolicies();
    }
}
