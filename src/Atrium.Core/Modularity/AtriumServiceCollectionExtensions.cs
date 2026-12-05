using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Atrium.Modularity;

/// <summary>
/// Registration helpers that make the design's precedence rule — "an explicit registration wins" — checkable
/// rather than aspirational.
/// </summary>
public static class AtriumServiceCollectionExtensions
{
    /// <summary>
    /// Adds a placeholder implementation for a contract, and records that Atrium supplied it.
    /// </summary>
    /// <remarks>
    /// Use this for the default that exists so a host without the real implementation still composes: the
    /// deny-all membership check, the grant store that grants nothing, the subject read from an ambient
    /// scope. Recording it is what lets the module that owns the real implementation take over later without
    /// ever touching a registration the host made.
    /// </remarks>
    /// <param name="services">The collection a module is configuring.</param>
    /// <param name="descriptor">The placeholder registration.</param>
    /// <returns><see langword="true"/> when the placeholder was added, <see langword="false"/> when a registration already existed.</returns>
    public static bool TryAddFrameworkDefault(this IServiceCollection services, ServiceDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(descriptor);

        if (services.Any(existing => existing.ServiceType == descriptor.ServiceType))
        {
            return false;
        }

        services.Add(descriptor);
        MarkFrameworkDefault(services, descriptor);
        return true;
    }

    /// <summary>
    /// Installs <paramref name="replacement"/> when the current registration is an Atrium placeholder, adds
    /// it when nobody registered the contract, and otherwise leaves the collection alone.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A module that supplies a real implementation must beat another module's placeholder — account data
    /// over a deny-all membership check, the request subject over an ambient one — and that override is
    /// framework talking to framework. A host registration is not: silently discarding the implementation the
    /// deployment chose is the failure mode this framework forbids, because the host finds out from behavior
    /// weeks later rather than from a message.
    /// </para>
    /// <para>
    /// A registration that was never marked — another library's default, or one made through a factory the
    /// framework cannot describe — is left alone for the same reason. Overriding is the exception the marker
    /// grants, not the default.
    /// </para>
    /// </remarks>
    /// <param name="services">The collection a module is configuring.</param>
    /// <param name="replacement">The registration to install; its service type identifies the contract.</param>
    /// <returns>
    /// <see langword="true"/> when the collection now carries <paramref name="replacement"/>;
    /// <see langword="false"/> when an existing registration that is not an Atrium placeholder won.
    /// </returns>
    public static bool ReplaceFrameworkDefault(this IServiceCollection services, ServiceDescriptor replacement)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(replacement);

        for (var index = services.Count - 1; index >= 0; index--)
        {
            if (services[index].ServiceType != replacement.ServiceType)
            {
                continue;
            }

            if (!IsMarkedPlaceholder(services, services[index]))
            {
                return false;
            }

            services[index] = replacement;
            MarkFrameworkDefault(services, replacement);
            return true;
        }

        services.Add(replacement);
        MarkFrameworkDefault(services, replacement);
        return true;
    }

    static void MarkFrameworkDefault(IServiceCollection services, ServiceDescriptor descriptor)
    {
        var implementation = descriptor.ImplementationType ?? descriptor.ImplementationInstance?.GetType();
        if (implementation is not null)
        {
            services.AddSingleton(new AtriumFrameworkDefault(descriptor.ServiceType, implementation));
        }
    }

    static bool IsMarkedPlaceholder(IServiceCollection services, ServiceDescriptor descriptor)
    {
        var implementation = descriptor.ImplementationType ?? descriptor.ImplementationInstance?.GetType();
        if (implementation is null)
        {
            // A factory could build anything; the framework does not claim to know that the result is its own.
            return false;
        }

        foreach (var registered in services)
        {
            if (registered.ServiceType == typeof(AtriumFrameworkDefault)
                && registered.ImplementationInstance is AtriumFrameworkDefault marker
                && marker.ServiceType == descriptor.ServiceType
                && marker.ImplementationType == implementation)
            {
                return true;
            }
        }

        return false;
    }
}
