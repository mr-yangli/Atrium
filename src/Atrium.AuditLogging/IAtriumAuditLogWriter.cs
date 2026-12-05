using Atrium.Uow;

namespace Atrium.AuditLogging;

/// <summary>
/// Records operations and their entity changes, redacted, in the same transaction as the change.
/// </summary>
/// <remarks>
/// <para>
/// Writing the audit rows through the active unit of work is deliberate: an entry must not survive a
/// rollback that discarded the change it describes, and an operation that succeeded must not lose its
/// record because a later step failed. Rows therefore commit or vanish with the data.
/// </para>
/// <para>
/// Diagnostics logging is a separate concern. An audit entry is a business and security fact with its own
/// retention and query path, and it is not a copy of the data: every value passes through
/// <see cref="IAtriumAuditValueRedactor"/> and a length cap before it is stored.
/// </para>
/// </remarks>
public interface IAtriumAuditLogWriter : IAtriumUnitOfWorkParticipant
{
    /// <summary>
    /// Opens a request audit context, called by the HTTP middleware before the pipeline runs.
    /// </summary>
    /// <remarks>
    /// Status, duration, and response are unknowable until the pipeline finishes, so the root row waits for
    /// <see cref="CompleteRequestAsync"/> while the entity changes already gathered inside the unit of work
    /// commit with the data they describe. A request that never wrote anything still gets one root row.
    /// </remarks>
    void BeginRequest(AtriumAuditRequestInfo request);

    /// <summary>
    /// Writes or completes the root row of a request opened with <see cref="BeginRequest"/>.
    /// </summary>
    /// <param name="result">One of the <see cref="AtriumAuditResult"/> values.</param>
    /// <param name="statusCode">Response status, which the pipeline only knows once it finished.</param>
    /// <param name="failureMessage">Safe failure text, or null when the operation completed normally.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    ValueTask CompleteRequestAsync(
        string result,
        int? statusCode = null,
        string? failureMessage = null,
        CancellationToken cancellationToken = default);

    /// <summary>Whether this context already committed a root row, which makes completion mandatory.</summary>
    bool HasWrittenRows { get; }

    /// <summary>Names the operation being audited; overrides any previous name in this scope.</summary>
    void SetAction(string action);

    /// <summary>
    /// Names the operation only when nobody has yet: the fallback a layer uses when it knows a better label
    /// than the route, without overruling the application's own choice.
    /// </summary>
    /// <param name="action">The label to apply if none was set.</param>
    void SetActionIfUnset(string action);

    /// <summary>
    /// Adds one service call to the operation, with its parameters. Non-HTTP entry points get the same
    /// shape as a request, and one operation can carry several calls.
    /// </summary>
    void AddAction(AtriumAuditActionInfo action);

    /// <summary>
    /// Offers a response body for storage. Whether it is kept depends on the response options, never on
    /// the caller.
    /// </summary>
    void SetResponse(string? body, string? contentType);

    /// <summary>Adds one error surfaced by the operation, shaped by the exception options.</summary>
    void AddError(Exception exception);

    /// <summary>
    /// Writes the buffered entry and its rows now. Call this to record a refusal or a failure that never
    /// reaches a commit; otherwise the unit of work flushes it when it saves.
    /// </summary>
    ValueTask SubmitAsync(
        string result = AtriumAuditResult.Success,
        string? failureMessage = null,
        CancellationToken cancellationToken = default);
}
