using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Atrium.AspNetCore.Idempotency;

/// <summary>Registers limits for opt-in idempotent API endpoints.</summary>
public static class AtriumIdempotencyServiceCollectionExtensions
{
    /// <summary>
    /// Registers idempotency options with their defaults and a partition resolver based on the verified
    /// subject. The host must also register a durable store; requests fail closed with 503 when it is
    /// unavailable.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Optional request/response limit configuration.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddAtriumIdempotency(
        this IServiceCollection services,
        Action<AtriumIdempotencyOptions>? configure = null)
        => Register(services, null, configure);

    /// <summary>
    /// Same as the single-argument form, reading the limits from the <c>Atrium:Idempotency</c> section.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Host configuration holding the <see cref="AtriumIdempotencyOptions"/> section.</param>
    /// <param name="configure">Optional overrides applied after the configuration is bound.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddAtriumIdempotency(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<AtriumIdempotencyOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return Register(services, configuration, configure);
    }

    static IServiceCollection Register(
        IServiceCollection services,
        IConfiguration? configuration,
        Action<AtriumIdempotencyOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(services);

        var optionsBuilder = services.AddOptions<AtriumIdempotencyOptions>();

        // Validation is registered once. A second pass would run the same rules again and report every
        // failure twice, which reads like two different problems in a startup log.
        if (services.All(static descriptor => descriptor.ServiceType != typeof(AtriumIdempotencyOptionsAnchor)))
        {
            services.AddSingleton<AtriumIdempotencyOptionsAnchor>();
            if (configuration is not null)
            {
                optionsBuilder.Bind(configuration.GetSection(AtriumIdempotencyOptions.SectionName));
            }

            optionsBuilder
                .Validate(static options => options.IsValid(),
                    "Idempotency request/response limits or retention period are outside supported bounds.")
                .ValidateOnStart();

            // The middleware reads the clock for leases and retention. A composed host already has the
            // framework default; a bare host that calls only this method would otherwise fail to build.
            services.TryAddSingleton<TimeProvider>(TimeProvider.System);

            // The subject-based resolver is a safe default, not a required choice: a host with a stricter
            // notion of a client replaces it, and TryAdd leaves that replacement alone.
            services.TryAddScoped<IAtriumIdempotencyPartitionResolver, AtriumPrincipalIdempotencyPartitionResolver>();
        }

        if (configure is not null)
        {
            optionsBuilder.Configure(configure);
        }

        return services;
    }

    // Internal so the convention scan, which only reads public types, never turns it into a service.
    sealed class AtriumIdempotencyOptionsAnchor;
}
