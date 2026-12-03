namespace Atrium.AuditLogging;

/// <summary>
/// One call to be written as an action row.
/// </summary>
/// <param name="MethodName">Method that ran.</param>
/// <param name="ServiceName">Service type name, when the call has one.</param>
/// <param name="Parameters">Parameter names to values; values are redacted before storage.</param>
/// <param name="DurationMilliseconds">How long the call took.</param>
public readonly record struct AtriumAuditActionInfo(
    string MethodName,
    string? ServiceName = null,
    IReadOnlyDictionary<string, object?>? Parameters = null,
    int DurationMilliseconds = 0);
