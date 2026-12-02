using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Spark.Options;

public static class SparkOptionsServiceCollectionExtensions
{
    public static OptionsBuilder<TOptions> AddSparkOptions<TOptions>(
        this IServiceCollection services,
        IConfiguration configuration)
        where TOptions : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var typeName = typeof(TOptions).Name;
        // MinioOptions follows the Minio configuration section convention.
        var sectionName = typeName.EndsWith("Options", StringComparison.Ordinal)
            ? typeName[..^"Options".Length]
            : typeName;

        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);
        return services.AddSparkOptions<TOptions>(configuration, sectionName);
    }

    public static OptionsBuilder<TOptions> AddSparkOptions<TOptions>(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName)
        where TOptions : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        return services.AddOptions<TOptions>()
            .Bind(configuration.GetSection(sectionName))
            .ValidateOnStart();
    }
}
