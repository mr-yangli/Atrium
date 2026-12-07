using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Motte.AspNetCore.Crypto;

/// <summary>Adds the opt-in encrypted-payload middleware to an ASP.NET Core pipeline.</summary>
public static class MottePayloadProtectionApplicationBuilderExtensions
{
    /// <summary>
    /// Adds encrypted request and response processing for endpoints marked with
    /// <see cref="Motte.AspNetCore.HttpApi.MottePayloadProtectionAttribute"/>.
    /// Call after routing and authorization, and before the inner <c>UseMotteExceptionHandler</c>.
    /// </summary>
    /// <param name="application">The application pipeline builder.</param>
    /// <returns>The same application pipeline builder for chaining.</returns>
    public static IApplicationBuilder UseMottePayloadProtection(this IApplicationBuilder application)
    {
        ArgumentNullException.ThrowIfNull(application);

        // Existence, not resolution: a replay store is normally scoped, and resolving one from the root
        // provider either fails under scope validation or captures it for the lifetime of the process. The
        // middleware takes its dependencies from each request scope, which is where they belong.
        var registered = application.ApplicationServices.GetRequiredService<IServiceProviderIsService>();
        foreach (var service in new[]
                 {
                     typeof(IMottePayloadKeyProvider),
                     typeof(IMottePayloadReplayStore),
                     typeof(Microsoft.Extensions.Options.IOptions<MottePayloadProtectionOptions>),
                 })
        {
            if (!registered.IsService(service))
            {
                throw new InvalidOperationException(
                    $"Payload protection needs {service.Name} to be registered. Call AddMottePayloadProtection first.");
            }
        }

        return application.UseMiddleware<MottePayloadProtectionMiddleware>();
    }
}
