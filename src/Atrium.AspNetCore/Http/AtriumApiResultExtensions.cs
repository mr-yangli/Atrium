using Microsoft.AspNetCore.Http;
using Atrium.Results;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace Atrium.AspNetCore.Http;

public static class AtriumApiResultExtensions
{
    public static IResult ToApiResult<T>(
        this AtriumResult<T> result,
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
            ? HttpResults.Ok(AtriumApiEnvelope<T>.Succeeded(result.Value, httpContext.TraceIdentifier))
            : HttpResults.Json(
                AtriumApiEnvelope<T>.Failed(
                    result.Error.Code,
                    result.Error.Message,
                    httpContext.TraceIdentifier),
                statusCode: failureStatusCode);
    }

    /// <summary>
    /// Maps a valueless application result, so a command that only reports acceptance still produces a
    /// real HTTP status instead of a successful envelope wrapping a failure.
    /// </summary>
    public static IResult ToApiResult(
        this AtriumResult result,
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
            ? HttpResults.Ok(AtriumApiEnvelope<object?>.Succeeded(null, httpContext.TraceIdentifier))
            : HttpResults.Json(
                AtriumApiEnvelope<object?>.Failed(
                    result.Error.Code,
                    result.Error.Message,
                    httpContext.TraceIdentifier),
                statusCode: failureStatusCode);
    }
}
