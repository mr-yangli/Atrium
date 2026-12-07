using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Motte.AspNetCore.Idempotency;
using Motte.Idempotency;

namespace Motte.AspNetCore;

/// <summary>Adds idempotency response handling for explicitly marked endpoints.</summary>
public static class MotteIdempotencyApplicationBuilderExtensions
{
    /// <summary>
    /// Adds idempotency after routing, authentication, authorization, and any request decryption
    /// middleware. An exception handler should also be registered inside this middleware so handled
    /// endpoint failures can be stored and replayed.
    /// </summary>
    /// <param name="application">The application pipeline builder.</param>
    /// <returns>The same pipeline builder.</returns>
    public static IApplicationBuilder UseMotteIdempotency(this IApplicationBuilder application)
    {
        ArgumentNullException.ThrowIfNull(application);
        var serviceProviderIsService =
            application.ApplicationServices.GetRequiredService<IServiceProviderIsService>();
        if (!serviceProviderIsService.IsService(typeof(IMotteIdempotencyStore)))
        {
            throw new InvalidOperationException(
                $"Register an {nameof(IMotteIdempotencyStore)} before enabling Motte idempotency.");
        }

        if (!serviceProviderIsService.IsService(typeof(IMotteIdempotencyPartitionResolver)))
        {
            throw new InvalidOperationException(
                $"Register an {nameof(IMotteIdempotencyPartitionResolver)} before enabling Motte idempotency.");
        }

        application.ApplicationServices.GetRequiredService<IOptions<MotteIdempotencyOptions>>();
        return application.UseMiddleware<MotteIdempotencyMiddleware>();
    }
}
