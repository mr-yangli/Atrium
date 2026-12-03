using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Atrium.AspNetCore.Idempotency;
using Atrium.Idempotency;

namespace Atrium.AspNetCore;

/// <summary>Adds idempotency response handling for explicitly marked endpoints.</summary>
public static class AtriumIdempotencyApplicationBuilderExtensions
{
    /// <summary>
    /// Adds idempotency after routing, authentication, authorization, and any request decryption
    /// middleware. An exception handler should also be registered inside this middleware so handled
    /// endpoint failures can be stored and replayed.
    /// </summary>
    /// <param name="application">The application pipeline builder.</param>
    /// <returns>The same pipeline builder.</returns>
    public static IApplicationBuilder UseAtriumIdempotency(this IApplicationBuilder application)
    {
        ArgumentNullException.ThrowIfNull(application);
        var serviceProviderIsService =
            application.ApplicationServices.GetRequiredService<IServiceProviderIsService>();
        if (!serviceProviderIsService.IsService(typeof(IAtriumIdempotencyStore)))
        {
            throw new InvalidOperationException(
                $"Register an {nameof(IAtriumIdempotencyStore)} before enabling Atrium idempotency.");
        }

        if (!serviceProviderIsService.IsService(typeof(IAtriumIdempotencyPartitionResolver)))
        {
            throw new InvalidOperationException(
                $"Register an {nameof(IAtriumIdempotencyPartitionResolver)} before enabling Atrium idempotency.");
        }

        application.ApplicationServices.GetRequiredService<IOptions<AtriumIdempotencyOptions>>();
        return application.UseMiddleware<AtriumIdempotencyMiddleware>();
    }
}
