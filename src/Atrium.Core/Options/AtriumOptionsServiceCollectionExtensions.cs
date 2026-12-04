using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Atrium.Options;

/// <summary>Options helpers that bind from configuration and validate at startup.</summary>
public static class AtriumOptionsServiceCollectionExtensions
{
/// <summary>Binds <typeparamref name="TOptions"/> from the section named after the type and validates it when the host starts, so a malformed configuration fails startup rather than the first request that reads a value.</summary>
    public static OptionsBuilder<TOptions> AddAtriumOptions<TOptions>(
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
        return services.AddAtriumOptions<TOptions>(configuration, sectionName);
    }

/// <summary>Same as the single-argument form with an explicit configuration section, for hosts that keep settings under a different root.</summary>
    public static OptionsBuilder<TOptions> AddAtriumOptions<TOptions>(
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
