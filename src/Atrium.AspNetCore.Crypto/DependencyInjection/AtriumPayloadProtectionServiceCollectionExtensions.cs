using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Atrium.AspNetCore.Crypto.DependencyInjection;

/// <summary>Registers services and limits for encrypted JSON payload handling.</summary>
public static class AtriumPayloadProtectionServiceCollectionExtensions
{
    /// <summary>
    /// Registers payload protection. The host must also register a key provider and an atomic replay store.
    /// </summary>
    /// <param name="services">The service collection to update.</param>
    /// <param name="configure">Optional payload limits.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddAtriumPayloadProtection(
        this IServiceCollection services,
        Action<AtriumPayloadProtectionOptions>? configure = null)
        => Register(services, null, configure);

    /// <summary>
    /// Same as the single-argument form, reading the limits from the <c>Atrium:PayloadProtection</c> section.
    /// </summary>
    /// <param name="services">The service collection to update.</param>
    /// <param name="configuration">Host configuration holding the <see cref="AtriumPayloadProtectionOptions"/> section.</param>
    /// <param name="configure">Optional overrides applied after the configuration is bound.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddAtriumPayloadProtection(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<AtriumPayloadProtectionOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return Register(services, configuration, configure);
    }

    static IServiceCollection Register(
        IServiceCollection services,
        IConfiguration? configuration,
        Action<AtriumPayloadProtectionOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        var builder = services.AddOptions<AtriumPayloadProtectionOptions>();

        // Validation is registered once: a second pass would report each failure twice in a startup log.
        if (services.All(static descriptor => descriptor.ServiceType != typeof(AtriumPayloadProtectionOptionsAnchor)))
        {
            services.AddSingleton<AtriumPayloadProtectionOptionsAnchor>();
            if (configuration is not null)
            {
                builder.Bind(configuration.GetSection(AtriumPayloadProtectionOptions.SectionName));
            }

            builder
                .Validate(
                    static value => value.MaxPayloadBytes is > 0 and <= 16 * 1024 * 1024,
                    "MaxPayloadBytes must be between 1 byte and 16 MiB.")
                .Validate(
                    static value => value.AllowedClockSkew > TimeSpan.Zero
                        && value.AllowedClockSkew <= TimeSpan.FromMinutes(10),
                    "AllowedClockSkew must be greater than zero and at most ten minutes.")
                .ValidateOnStart();
        }

        if (configure is not null)
        {
            services.Configure(configure);
        }

        return services;
    }

    // Internal so the convention scan, which only reads public types, never turns it into a service.
    sealed class AtriumPayloadProtectionOptionsAnchor;
}
