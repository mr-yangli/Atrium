using Microsoft.Extensions.DependencyInjection;

namespace Atrium.ObjectMapping.DependencyInjection;

/// <summary>Provides explicit dependency injection registration for object mappers.</summary>
public static class AtriumObjectMappingServiceCollectionExtensions
{
    /// <summary>Registers a strongly typed mapper without runtime assembly scanning.</summary>
    /// <typeparam name="TSource">The source type.</typeparam>
    /// <typeparam name="TDestination">The destination type.</typeparam>
    /// <typeparam name="TMapper">The mapper implementation.</typeparam>
    /// <param name="services">The service collection to update.</param>
    /// <returns>The same service collection for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// A mapper for the source and destination types is already registered.
    /// </exception>
    public static IServiceCollection AddAtriumObjectMapper<TSource, TDestination, TMapper>(
        this IServiceCollection services)
        where TSource : notnull
        where TDestination : notnull
        where TMapper : class, IAtriumObjectMapper<TSource, TDestination>
    {
        ArgumentNullException.ThrowIfNull(services);

        var serviceType = typeof(IAtriumObjectMapper<TSource, TDestination>);
        if (services.Any(descriptor => descriptor.ServiceType == serviceType))
        {
            throw new InvalidOperationException(
                $"A mapper from '{typeof(TSource)}' to '{typeof(TDestination)}' is already registered.");
        }

        services.AddScoped(serviceType, typeof(TMapper));
        return services;
    }
}
