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
}
