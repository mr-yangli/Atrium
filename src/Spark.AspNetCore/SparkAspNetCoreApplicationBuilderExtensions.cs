using Microsoft.AspNetCore.Builder;

namespace Spark.AspNetCore;

public static class SparkAspNetCoreApplicationBuilderExtensions
{
    public static IApplicationBuilder UseSparkExceptionHandler(this IApplicationBuilder application)
    {
        ArgumentNullException.ThrowIfNull(application);
        return application.UseExceptionHandler();
    }
}
