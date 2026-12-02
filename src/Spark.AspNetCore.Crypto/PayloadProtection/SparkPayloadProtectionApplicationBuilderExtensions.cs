using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Spark.AspNetCore.Crypto;

/// <summary>Adds the opt-in encrypted-payload middleware to an ASP.NET Core pipeline.</summary>
public static class SparkPayloadProtectionApplicationBuilderExtensions
{
    /// <summary>
    /// Adds encrypted request and response processing for endpoints marked with
    /// <see cref="Spark.AspNetCore.HttpApi.SparkPayloadProtectionAttribute"/>.
    /// Call after routing and authorization, and before the inner <c>UseSparkExceptionHandler</c>.
    /// </summary>
    /// <param name="application">The application pipeline builder.</param>
    /// <returns>The same application pipeline builder for chaining.</returns>
    public static IApplicationBuilder UseSparkPayloadProtection(this IApplicationBuilder application)
    {
        ArgumentNullException.ThrowIfNull(application);
        application.ApplicationServices.GetRequiredService<ISparkPayloadKeyProvider>();
        application.ApplicationServices.GetRequiredService<ISparkPayloadReplayStore>();
        application.ApplicationServices.GetRequiredService<IOptions<SparkPayloadProtectionOptions>>();
        return application.UseMiddleware<SparkPayloadProtectionMiddleware>();
    }
}
