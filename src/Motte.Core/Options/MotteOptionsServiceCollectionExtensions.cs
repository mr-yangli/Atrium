using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Motte.Options;

/// <summary>Options helpers that bind from configuration and validate at startup.</summary>
public static class MotteOptionsServiceCollectionExtensions
{
    /// <summary>Binds <typeparamref name="TOptions"/> from the section named after the type and validates it when the host starts, so a malformed configuration fails startup rather than the first request that reads a value.</summary>
    public static OptionsBuilder<TOptions> AddMotteOptions<TOptions>(
        this IServiceCollection services,
        IConfiguration configuration)
        where TOptions : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        return services.AddMotteOptions<TOptions>(configuration, InferSectionName(typeof(TOptions)));
    }

    /// <summary>Same as the single-argument form with an explicit configuration section, for hosts that keep settings under a different root.</summary>
    public static OptionsBuilder<TOptions> AddMotteOptions<TOptions>(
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

    /// <summary>
    /// Derives the configuration section of an options type from its name, so a module and the host helper
    /// agree on where a setting lives without either listing the other's types.
    /// </summary>
    /// <remarks>
    /// <c>MinioOptions</c> reads <c>Minio</c>. A framework type keeps its namespace:
    /// <c>MotteJwtOptions</c> reads <c>Motte:Jwt</c>, which groups every module under one <c>Motte</c>
    /// section instead of scattering <c>MotteJwt</c>, <c>MotteIdentity</c> and the rest at the root.
    /// </remarks>
    internal static string InferSectionName(Type optionsType)
    {
        var typeName = optionsType.Name;
        if (typeName.EndsWith("Options", StringComparison.Ordinal))
        {
            typeName = typeName[..^"Options".Length];
        }

        // A type literally named "Options" has no section to infer; binding the whole configuration into it
        // would silently read unrelated keys as if they were settings.
        ArgumentException.ThrowIfNullOrWhiteSpace(typeName);

        if (typeName == "Motte")
        {
            return typeName;
        }

        return typeName.StartsWith("Motte", StringComparison.Ordinal)
            ? "Motte:" + typeName["Motte".Length..]
            : typeName;
    }
}
