using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Spark.Validation;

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

        if (exception is SparkValidationException validationException)
        {
            httpContext.Response.Clear();
            httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
            await httpContext.Response.WriteAsJsonAsync(
                new SparkApiEnvelope<IReadOnlyList<SparkValidationError>>(
                    false,
                    SparkValidationException.ErrorCode,
                    SparkValidationException.PublicMessage,
                    validationException.Errors,
                    httpContext.TraceIdentifier),
                cancellationToken).ConfigureAwait(false);
            return true;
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
