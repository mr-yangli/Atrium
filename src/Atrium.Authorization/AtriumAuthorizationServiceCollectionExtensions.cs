using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Atrium.Authorization;

/// <summary>Authorization pipeline registration.</summary>
public static class AtriumAuthorizationServiceCollectionExtensions
{
    /// <summary>
    /// Wraps the registered <see cref="IAuthorizationPolicyProvider"/> so that a bare permission name is
    /// a usable policy, while explicitly registered policies keep priority.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="AtriumAuthorizationModule"/> calls this itself, so a host normally does not. Calling it
    /// again is a no-op, and it remains the way to wire the policies for a host that composes without that
    /// module: it wraps rather than replaces the existing provider, so a host that supplied its own keeps its
    /// behavior for names it recognizes. A custom provider must therefore be registered before this call.
    /// </para>
    /// <para>
    /// A bare name resolves to the requirement <see cref="AtriumPermissionRequirement"/>; a name no module
    /// defines resolves to a policy that denies, because a typo in a policy must not open an endpoint.
    /// </para>
    /// </remarks>
    public static IServiceCollection AddAtriumPermissionPolicies(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOptions<AuthorizationOptions>();

        // One wiring is enough: a second call would only wrap the wrapper, since by then the provider it
        // finds is the one this method installed.
        if (services.Any(descriptor => descriptor.ServiceType == typeof(AtriumPermissionPolicyAnchor)))
        {
            return services;
        }

        services.AddSingleton<AtriumPermissionPolicyAnchor>();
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

    // Internal on purpose: the convention scan only considers public types, so this never becomes a service.
    sealed class AtriumPermissionPolicyAnchor;
}
