using Microsoft.AspNetCore.Http;
using Spark.Results;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace Spark.AspNetCore.Http;

public static class SparkApiResultExtensions
{
    public static IResult ToApiResult<T>(
        this SparkResult<T> result,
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
            ? HttpResults.Ok(SparkApiEnvelope<T>.Succeeded(result.Value, httpContext.TraceIdentifier))
            : HttpResults.Json(
                SparkApiEnvelope<T>.Failed(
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
        this SparkResult result,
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
            ? HttpResults.Ok(SparkApiEnvelope<object?>.Succeeded(null, httpContext.TraceIdentifier))
            : HttpResults.Json(
                SparkApiEnvelope<object?>.Failed(
                    result.Error.Code,
                    result.Error.Message,
                    httpContext.TraceIdentifier),
                statusCode: failureStatusCode);
    }
}
