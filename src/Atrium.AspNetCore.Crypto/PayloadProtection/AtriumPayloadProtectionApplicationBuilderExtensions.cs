using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Atrium.AspNetCore.Crypto;

/// <summary>Adds the opt-in encrypted-payload middleware to an ASP.NET Core pipeline.</summary>
public static class AtriumPayloadProtectionApplicationBuilderExtensions
{
    /// <summary>
    /// Adds encrypted request and response processing for endpoints marked with
    /// <see cref="Atrium.AspNetCore.HttpApi.AtriumPayloadProtectionAttribute"/>.
    /// Call after routing and authorization, and before the inner <c>UseAtriumExceptionHandler</c>.
    /// </summary>
    /// <param name="application">The application pipeline builder.</param>
    /// <returns>The same application pipeline builder for chaining.</returns>
    public static IApplicationBuilder UseAtriumPayloadProtection(this IApplicationBuilder application)
    {
        ArgumentNullException.ThrowIfNull(application);

        // Existence, not resolution: a replay store is normally scoped, and resolving one from the root
        // provider either fails under scope validation or captures it for the lifetime of the process. The
        // middleware takes its dependencies from each request scope, which is where they belong.
        var registered = application.ApplicationServices.GetRequiredService<IServiceProviderIsService>();
        foreach (var service in new[]
                 {
                     typeof(IAtriumPayloadKeyProvider),
                     typeof(IAtriumPayloadReplayStore),
                     typeof(Microsoft.Extensions.Options.IOptions<AtriumPayloadProtectionOptions>),
                 })
        {
            if (!registered.IsService(service))
            {
                throw new InvalidOperationException(
                    $"Payload protection needs {service.Name} to be registered. Call AddAtriumPayloadProtection first.");
            }
        }

        return application.UseMiddleware<AtriumPayloadProtectionMiddleware>();
    }
}
