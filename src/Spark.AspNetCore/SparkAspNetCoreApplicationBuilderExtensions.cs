using System.Runtime.ExceptionServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Spark.AspNetCore;

public static class SparkAspNetCoreApplicationBuilderExtensions
{
    public static IApplicationBuilder UseSparkExceptionHandler(this IApplicationBuilder application)
    {
        ArgumentNullException.ThrowIfNull(application);
        return application.UseExceptionHandler(new ExceptionHandlerOptions
        {
            ExceptionHandler = async httpContext =>
            {
                var exceptionFeature = httpContext.Features.Get<IExceptionHandlerFeature>()
                    ?? throw new InvalidOperationException(
                        "The exception handler middleware did not provide an exception feature.");

                foreach (var exceptionHandler in httpContext.RequestServices
                             .GetServices<IExceptionHandler>())
                {
                    if (await exceptionHandler.TryHandleAsync(
                            httpContext,
                            exceptionFeature.Error,
                            httpContext.RequestAborted)
                        .ConfigureAwait(false))
                    {
                        return;
                    }
                }

                ExceptionDispatchInfo.Capture(exceptionFeature.Error).Throw();
            }
        });
    }
}
