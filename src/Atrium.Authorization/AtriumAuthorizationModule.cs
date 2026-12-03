using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Atrium.Caching;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>
/// Registers permission definitions, the checker, grant providers, resource authorization, and the
/// execution scope.
/// </summary>
/// <remarks>
/// Grant providers need an <see cref="IPermissionGrantStore"/>; until the identity layer registers one, the
/// default store returns nothing and every permission check denies. Policy provider registration is a
/// separate, deliberate step through <see cref="AtriumAuthorizationServiceCollectionExtensions"/>.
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
        services.AddOptions<AtriumAuthorizationOptions>()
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

        services.TryAddSingleton<IPermissionDefinitionManager, PermissionDefinitionManager>();
        services.TryAddSingleton<AtriumPermissionCache>();
        services.TryAddSingleton<IAtriumPermissionCache>(
            static provider => provider.GetRequiredService<AtriumPermissionCache>());
        services.TryAddSingleton<IAtriumPermissionCacheInvalidator>(
            static provider => provider.GetRequiredService<AtriumPermissionCache>());
        services.TryAddSingleton<IAtriumPermissionGrantPolicy, AtriumPermissionGrantPolicy>();
        services.TryAddScoped<IAtriumPermissionChecker, AtriumPermissionChecker>();
        services.TryAddScoped<IAtriumResourceAuthorizationService, AtriumResourceAuthorizationService>();
        services.TryAddScoped<IAtriumExecutionScope, AtriumExecutionScope>();
        services.TryAddScoped<IPermissionGrantStore, EmptyPermissionGrantStore>();
        services.TryAddEnumerable(
            ServiceDescriptor.Scoped<IPermissionValueProvider, RolePermissionValueProvider>());
        services.TryAddEnumerable(
            ServiceDescriptor.Scoped<IPermissionValueProvider, UserPermissionValueProvider>());
    }
}
