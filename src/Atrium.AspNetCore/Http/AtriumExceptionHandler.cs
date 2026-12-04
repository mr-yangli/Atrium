using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Atrium.Authorization;
using Atrium.Validation;

namespace Atrium.AspNetCore.Http;

/// <summary>Creates the handler.</summary>
public sealed class AtriumExceptionHandler(ILogger<AtriumExceptionHandler> logger) : IExceptionHandler
{
    /// <summary>Writes the response for <paramref name="exception"/>. Returning false lets the host's own handler run, which is what keeps developer exception pages working.</summary>
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (httpContext.Response.HasStarted)
        {
            return false;
        }

        if (exception is AtriumValidationException validationException)
        {
            await AtriumApiResponseWriter.WriteFailureAsync(
                httpContext,
                StatusCodes.Status400BadRequest,
                AtriumValidationException.ErrorCode,
                AtriumValidationException.PublicMessage,
                validationException.Errors,
                cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (exception is AtriumForbiddenException forbidden)
        {
            // The exception's message is authored for public display; its reason and permission stay in
            // server logs and audit records, never in a 403 envelope.
            await AtriumApiResponseWriter.WriteFailureAsync(
                httpContext,
                StatusCodes.Status403Forbidden,
                forbidden.Code,
                forbidden.Message,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (exception is AtriumHttpException httpException)
        {
            if (httpException.StatusCode >= StatusCodes.Status500InternalServerError)
            {
                logger.LogError(
                    exception,
                    "Application HTTP exception. Code: {Code}; TraceId: {TraceId}",
                    httpException.Code,
                    httpContext.TraceIdentifier);
            }

            await AtriumApiResponseWriter.WriteFailureAsync(
                httpContext,
                httpException.StatusCode,
                httpException.Code,
                httpException.PublicMessage,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (exception is BadHttpRequestException badRequest
            && badRequest.StatusCode is >= StatusCodes.Status400BadRequest
                and < StatusCodes.Status500InternalServerError)
        {
            var (code, message) = badRequest.StatusCode switch
            {
                StatusCodes.Status413PayloadTooLarge =>
                    ("PayloadTooLarge", "The request body exceeds the allowed size."),
                StatusCodes.Status415UnsupportedMediaType =>
                    ("UnsupportedMediaType", "The request content type is not supported."),
                _ => ("RequestRejected", "The request could not be processed.")
            };
            await AtriumApiResponseWriter.WriteFailureAsync(
                httpContext,
                badRequest.StatusCode,
                code,
                message,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return true;
        }

        logger.LogError(
            exception,
            "Unhandled request exception. TraceId: {TraceId}",
            httpContext.TraceIdentifier);

        await AtriumApiResponseWriter.WriteFailureAsync(
            httpContext,
            StatusCodes.Status500InternalServerError,
            "InternalServerError",
            "An unexpected error occurred.",
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return true;
    }
}
