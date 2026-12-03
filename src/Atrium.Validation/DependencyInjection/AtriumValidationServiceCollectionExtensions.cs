using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Atrium.Validation;

namespace Atrium.Validation.DependencyInjection;

/// <summary>Provides dependency injection registration for Atrium validation.</summary>
public static class AtriumValidationServiceCollectionExtensions
{
    /// <summary>Registers the default validator and typed validation services.</summary>
    /// <param name="services">The service collection to update.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddAtriumValidation(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddEnumerable(
            ServiceDescriptor.Scoped(
                typeof(IAtriumValidator<>),
                typeof(DataAnnotationsAtriumValidator<>)));
        services.TryAddScoped(
            typeof(IAtriumValidationService<>),
            typeof(AtriumValidationService<>));

        return services;
    }
}
