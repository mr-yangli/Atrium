using System.Runtime.ExceptionServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Motte.AspNetCore;

/// <summary>Pipeline registration for the HTTP layer.</summary>
public static class MotteAspNetCoreApplicationBuilderExtensions
{
    /// <summary>Adds the envelope-producing exception handler.</summary>
    public static IApplicationBuilder UseMotteExceptionHandler(this IApplicationBuilder application)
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
