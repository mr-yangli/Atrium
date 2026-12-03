using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.RateLimiting;

namespace Atrium.AspNetCore;

/// <summary>Adds ASP.NET Core's configured rate-limiting middleware to the request pipeline.</summary>
public static class AtriumRateLimitingApplicationBuilderExtensions
{
    /// <summary>
    /// Adds rate limiting after endpoint routing and, for identity-based partitions, after authentication.
    /// </summary>
    /// <param name="application">The application pipeline builder.</param>
    /// <returns>The same pipeline builder.</returns>
    public static IApplicationBuilder UseAtriumRateLimiter(this IApplicationBuilder application)
    {
        ArgumentNullException.ThrowIfNull(application);
        application.ApplicationServices.GetRequiredService<IOptions<RateLimiterOptions>>();
        return application.UseRateLimiter();
    }
}
