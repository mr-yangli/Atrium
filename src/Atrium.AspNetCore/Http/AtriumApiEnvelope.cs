namespace Atrium.AspNetCore.Http;

/// <summary>
/// Uniform HTTP response shape for every Atrium endpoint.
/// </summary>
/// <remarks>
/// Success and failure differ only by <see cref="Success"/>, so a client branches once and then reads either
/// <see cref="Data"/> or the error pair. The shape is a contract with callers: adding fields is fine, changing
/// what <see cref="Code"/> means is not.
/// </remarks>
/// <param name="Success">Whether the call produced the intended result. Distinct from an HTTP 2xx: a handled
/// failure still returns an envelope, with a status chosen by the mapping.</param>
/// <param name="Code">Stable machine code. <c>Ok</c> on success, otherwise an application or framework error
/// code that clients may branch on.</param>
/// <param name="Message">Human-readable text, safe to display. Never a stack trace or internal detail.</param>
/// <param name="Data">Payload on success; the default value on failure.</param>
/// <param name="TraceId">Identifier joining the response to the server log for that request.</param>
public sealed record AtriumApiEnvelope<T>(
    bool Success,
    string Code,
    string Message,
    T? Data,
    string TraceId)
{
    /// <summary>Wraps a successful payload.</summary>
    public static AtriumApiEnvelope<T> Succeeded(T data, string traceId)
        => new(true, "Ok", "", data, traceId);

    /// <summary>Wraps a failure with a stable code and a displayable message.</summary>
    public static AtriumApiEnvelope<T> Failed(string code, string message, string traceId)
        => new(false, code, message, default, traceId);
}
