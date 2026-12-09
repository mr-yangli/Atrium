using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Motte.AspNetCore.Http;

/// <summary>Writes the framework's standard JSON error envelope and HTTP status.</summary>
public static class MotteApiResponseWriter
{
    /// <summary>
    /// Replaces the current response with a safe error envelope.
    /// Callers must provide a public message that does not contain secrets or internal details.
    /// </summary>
    /// <param name="httpContext">The current HTTP context.</param>
    /// <param name="statusCode">The HTTP status code to return.</param>
    /// <param name="code">The stable machine-readable error code.</param>
    /// <param name="message">The public error message.</param>
    /// <param name="data">Optional structured error details.</param>
    /// <param name="cancellationToken">A token used to cancel the response write.</param>
    /// <param name="configureHeaders">Optional headers to add after the existing response is cleared.</param>
    public static async Task WriteFailureAsync(
        HttpContext httpContext,
        int statusCode,
        string code,
        string message,
        object? data = null,
        CancellationToken cancellationToken = default,
        Action<IHeaderDictionary>? configureHeaders = null)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (statusCode is < 400 or > 599)
        {
            throw new ArgumentOutOfRangeException(
                nameof(statusCode),
                statusCode,
                "Error responses require an HTTP status code between 400 and 599.");
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        var response = httpContext.Response;
        if (response.HasStarted)
        {
            throw new InvalidOperationException("The response has already started.");
        }

        response.Clear();
        response.StatusCode = statusCode;
        response.Headers.CacheControl = "no-store";

        // The correlation id is the one value a caller needs precisely when the body is an error, and a
        // response reset is exactly what drops it: this writer clears, and the ASP.NET Core exception
        // handler clears before it even reaches here. So it is taken from the ambient provider rather than
        // read back off a response that may no longer carry it. Hosts without the correlation step resolve
        // nothing and get nothing.
        var correlation = httpContext.RequestServices?.GetService<Motte.Security.IMotteCorrelationIdProvider>()?.CorrelationId;
        if (!string.IsNullOrEmpty(correlation))
        {
            response.Headers[CorrelationPipelineContributor.HeaderName] = correlation;
        }

        configureHeaders?.Invoke(response.Headers);
        await response.WriteAsJsonAsync(
            new MotteApiEnvelope<object?>(
                false,
                code,
                message,
                data,
                httpContext.TraceIdentifier),
            cancellationToken).ConfigureAwait(false);
    }
}
