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

/// <summary>Stand-in grant store used before identity persistence is wired, which grants nothing.</summary>
public sealed class EmptyPermissionGrantStore : IPermissionGrantStore
{
    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PermissionGrantRecord>> FindAsync(
        PermissionGrantQuery query,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IReadOnlyList<PermissionGrantRecord>>([]);
    }
}

/// <summary>Authorization pipeline registration.</summary>
public static class AtriumAuthorizationServiceCollectionExtensions
{
    /// <summary>
    /// Wraps the registered <see cref="IAuthorizationPolicyProvider"/> so that a bare permission name is
    /// a usable policy, while explicitly registered policies keep priority.
    /// </summary>
    /// <remarks>
    /// Call this from the host after <c>AddAuthorization</c> and with <see cref="AtriumAuthorizationModule"/>
    /// in the module graph. It wraps rather than replaces the existing provider, so a host that supplied
    /// its own keeps its behavior for names it recognizes.
    /// </remarks>
    public static IServiceCollection AddAtriumPermissionPolicies(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOptions<AuthorizationOptions>();
        var existing = FindPolicyProvider(services);

        // The handler is scoped because it evaluates the ambient subject through scoped services. ASP.NET
        // Core resolves every IAuthorizationHandler from the request scope, so a singleton would capture
        // the first request's dependencies.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAuthorizationHandler, AtriumPermissionHandler>());
        services.AddSingleton<IAuthorizationPolicyProvider>(provider => new AtriumPermissionPolicyProvider(
            CreateFallback(existing, provider),
            provider.GetRequiredService<IAtriumPermissionGrantPolicy>()));
        return services;
    }

    static ServiceDescriptor? FindPolicyProvider(IServiceCollection services)
    {
        for (var index = services.Count - 1; index >= 0; index--)
        {
            if (services[index].ServiceType == typeof(IAuthorizationPolicyProvider))
            {
                return services[index];
            }
        }

        return null;
    }

    static IAuthorizationPolicyProvider CreateFallback(ServiceDescriptor? descriptor, IServiceProvider provider)
    {
        if (descriptor is null)
        {
            return new DefaultAuthorizationPolicyProvider(
                provider.GetRequiredService<IOptions<AuthorizationOptions>>());
        }

        if (descriptor.ImplementationInstance is IAuthorizationPolicyProvider instance)
        {
            return instance;
        }

        if (descriptor.ImplementationFactory is { } factory)
        {
            return (IAuthorizationPolicyProvider)factory(provider);
        }

        return descriptor.ImplementationType is { } implementationType
            ? (IAuthorizationPolicyProvider)ActivatorUtilities.CreateInstance(provider, implementationType)
            : new DefaultAuthorizationPolicyProvider(provider.GetRequiredService<IOptions<AuthorizationOptions>>());
    }
}
