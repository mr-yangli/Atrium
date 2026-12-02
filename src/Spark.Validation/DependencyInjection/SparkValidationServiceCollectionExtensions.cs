using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Spark.Validation;

namespace Spark.Validation.DependencyInjection;

/// <summary>Provides dependency injection registration for Spark validation.</summary>
public static class SparkValidationServiceCollectionExtensions
{
    /// <summary>Registers the default validator and typed validation services.</summary>
    /// <param name="services">The service collection to update.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddSparkValidation(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddEnumerable(
            ServiceDescriptor.Scoped(
                typeof(ISparkValidator<>),
                typeof(DataAnnotationsSparkValidator<>)));
        services.TryAddScoped(
            typeof(ISparkValidationService<>),
            typeof(SparkValidationService<>));

        return services;
    }
}
