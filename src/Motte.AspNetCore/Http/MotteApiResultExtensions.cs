using Microsoft.AspNetCore.Http;
using Motte.Results;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace Motte.AspNetCore.Http;

/// <summary>Maps application results into HTTP responses.</summary>
public static class MotteApiResultExtensions
{
    /// <summary>Maps an application result to an HTTP response using the uniform envelope: success writes the payload, failure writes the stable code and a safe message with the chosen status.</summary>
    public static IResult ToApiResult<T>(
        this MotteResult<T> result,
        HttpContext httpContext,
        int failureStatusCode = StatusCodes.Status400BadRequest)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(httpContext);

        if (failureStatusCode is < 400 or > 599)
        {
            throw new ArgumentOutOfRangeException(
                nameof(failureStatusCode),
                failureStatusCode,
                "A failed application result must map to an HTTP error status.");
        }

        return result.IsSuccess
            ? HttpResults.Ok(MotteApiEnvelope<T>.Succeeded(result.Value, httpContext.TraceIdentifier))
            : HttpResults.Json(
                MotteApiEnvelope<T>.Failed(
                    result.Error.Code,
                    result.Error.Message,
                    httpContext.TraceIdentifier),
                statusCode: failureStatusCode);
    }

    /// <summary>
    /// Maps a valueless application result, so a command that only reports acceptance still produces a
    /// real HTTP status instead of a successful envelope wrapping a failure.
    /// </summary>
    /// <summary>Maps an <c>MotteResult</c> to an API result with an explicit failure status.</summary>
    public static IResult ToApiResult(
        this MotteResult result,
        HttpContext httpContext,
        int failureStatusCode = StatusCodes.Status400BadRequest)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(httpContext);
        if (failureStatusCode is < 400 or > 599)
        {
            throw new ArgumentOutOfRangeException(
                nameof(failureStatusCode),
                failureStatusCode,
                "A failed application result must map to an HTTP error status.");
        }

        return result.IsSuccess
            ? HttpResults.Ok(MotteApiEnvelope<object?>.Succeeded(null, httpContext.TraceIdentifier))
            : HttpResults.Json(
                MotteApiEnvelope<object?>.Failed(
                    result.Error.Code,
                    result.Error.Message,
                    httpContext.TraceIdentifier),
                statusCode: failureStatusCode);
    }
}
