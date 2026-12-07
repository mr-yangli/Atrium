namespace Motte.AuditLogging;

/// <summary>Reads stored audit entries within the ambient tenant.</summary>
public interface IMotteAuditLogQueryService
{
    /// <summary>Lists entries newest first.</summary>
    ValueTask<IReadOnlyList<MotteAuditLogRecord>> FindAsync(
        MotteAuditLogQuery filter,
        CancellationToken cancellationToken = default);

    /// <summary>Lists the changes recorded for one entry.</summary>
    ValueTask<IReadOnlyList<MotteAuditLogChangeRecord>> GetChangesAsync(
        long auditLogId,
        CancellationToken cancellationToken = default);

    /// <summary>Lists the service calls recorded for one entry, in the order they were added.</summary>
    ValueTask<IReadOnlyList<MotteAuditLogActionRecord>> GetActionsAsync(
        long auditLogId,
        CancellationToken cancellationToken = default);

    /// <summary>Lists the errors recorded for one entry, outermost exception first.</summary>
    ValueTask<IReadOnlyList<MotteAuditLogErrorRecord>> GetErrorsAsync(
        long auditLogId,
        CancellationToken cancellationToken = default);
}
