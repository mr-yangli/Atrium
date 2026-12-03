using Microsoft.Extensions.DependencyInjection;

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
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<AtriumPayloadProtectionOptions>()
            .Validate(
                static value => value.MaxPayloadBytes is > 0 and <= 16 * 1024 * 1024,
                "MaxPayloadBytes must be between 1 byte and 16 MiB.")
            .Validate(
                static value => value.AllowedClockSkew > TimeSpan.Zero
                    && value.AllowedClockSkew <= TimeSpan.FromMinutes(10),
                "AllowedClockSkew must be greater than zero and at most ten minutes.")
            .ValidateOnStart();

        if (configure is not null)
        {
            services.Configure(configure);
        }

        return services;
    }
}
