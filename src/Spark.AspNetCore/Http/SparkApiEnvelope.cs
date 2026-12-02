namespace Spark.AspNetCore.Http;

public sealed record SparkApiEnvelope<T>(
    bool Success,
    string Code,
    string Message,
    T? Data,
    string TraceId)
{
    public static SparkApiEnvelope<T> Succeeded(T data, string traceId)
        => new(true, "Ok", "", data, traceId);

    public static SparkApiEnvelope<T> Failed(string code, string message, string traceId)
        => new(false, code, message, default, traceId);
}
