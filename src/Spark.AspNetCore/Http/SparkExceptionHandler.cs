using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Spark.AspNetCore.Http;

public sealed class SparkExceptionHandler(ILogger<SparkExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (httpContext.Response.HasStarted)
        {
            return false;
        }

        logger.LogError(
            exception,
            "Unhandled request exception. TraceId: {TraceId}",
            httpContext.TraceIdentifier);

        httpContext.Response.Clear();
        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await httpContext.Response.WriteAsJsonAsync(
            SparkApiEnvelope<object?>.Failed(
                "InternalServerError",
                "An unexpected error occurred.",
                httpContext.TraceIdentifier),
            cancellationToken).ConfigureAwait(false);
        return true;
    }
}
