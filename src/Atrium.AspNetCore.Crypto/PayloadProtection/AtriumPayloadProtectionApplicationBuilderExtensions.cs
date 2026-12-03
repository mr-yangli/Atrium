using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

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
        application.ApplicationServices.GetRequiredService<IAtriumPayloadKeyProvider>();
        application.ApplicationServices.GetRequiredService<IAtriumPayloadReplayStore>();
        application.ApplicationServices.GetRequiredService<IOptions<AtriumPayloadProtectionOptions>>();
        return application.UseMiddleware<AtriumPayloadProtectionMiddleware>();
    }
}
