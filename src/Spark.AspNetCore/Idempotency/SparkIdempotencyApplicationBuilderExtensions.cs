using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Spark.AspNetCore.Idempotency;
using Spark.Idempotency;

namespace Spark.AspNetCore;

/// <summary>Adds idempotency response handling for explicitly marked endpoints.</summary>
public static class SparkIdempotencyApplicationBuilderExtensions
{
    /// <summary>
    /// Adds idempotency after routing, authentication, authorization, and any request decryption
    /// middleware. An exception handler should also be registered inside this middleware so handled
    /// endpoint failures can be stored and replayed.
    /// </summary>
    /// <param name="application">The application pipeline builder.</param>
    /// <returns>The same pipeline builder.</returns>
    public static IApplicationBuilder UseSparkIdempotency(this IApplicationBuilder application)
    {
        ArgumentNullException.ThrowIfNull(application);
        var serviceProviderIsService =
            application.ApplicationServices.GetRequiredService<IServiceProviderIsService>();
        if (!serviceProviderIsService.IsService(typeof(ISparkIdempotencyStore)))
        {
            throw new InvalidOperationException(
                $"Register an {nameof(ISparkIdempotencyStore)} before enabling Spark idempotency.");
        }

        if (!serviceProviderIsService.IsService(typeof(ISparkIdempotencyPartitionResolver)))
        {
            throw new InvalidOperationException(
                $"Register an {nameof(ISparkIdempotencyPartitionResolver)} before enabling Spark idempotency.");
        }

        application.ApplicationServices.GetRequiredService<IOptions<SparkIdempotencyOptions>>();
        return application.UseMiddleware<SparkIdempotencyMiddleware>();
    }
}
