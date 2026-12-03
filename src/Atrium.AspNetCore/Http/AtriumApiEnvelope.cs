namespace Atrium.AspNetCore.Http;

public sealed record AtriumApiEnvelope<T>(
    bool Success,
    string Code,
    string Message,
    T? Data,
    string TraceId)
{
    public static AtriumApiEnvelope<T> Succeeded(T data, string traceId)
        => new(true, "Ok", "", data, traceId);

    public static AtriumApiEnvelope<T> Failed(string code, string message, string traceId)
        => new(false, code, message, default, traceId);
}
