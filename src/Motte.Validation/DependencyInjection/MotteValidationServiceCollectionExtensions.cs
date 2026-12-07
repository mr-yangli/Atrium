using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Motte.Validation.DependencyInjection;

/// <summary>Provides dependency injection registration for Motte validation.</summary>
public static class MotteValidationServiceCollectionExtensions
{
    /// <summary>Registers the default validator and typed validation services.</summary>
    /// <param name="services">The service collection to update.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddMotteValidation(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddEnumerable(
            ServiceDescriptor.Scoped(
                typeof(IMotteValidator<>),
                typeof(DataAnnotationsMotteValidator<>)));
        services.TryAddScoped(
            typeof(IMotteValidationService<>),
            typeof(MotteValidationService<>));

        return services;
    }
}
