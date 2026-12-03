namespace Atrium.AuditLogging;

/// <summary>Reads stored audit entries within the ambient tenant.</summary>
public interface IAtriumAuditLogQueryService
{
    /// <summary>Lists entries newest first.</summary>
    ValueTask<IReadOnlyList<AtriumAuditLogRecord>> FindAsync(
        AtriumAuditLogQuery filter,
        CancellationToken cancellationToken = default);

    /// <summary>Lists the changes recorded for one entry.</summary>
    ValueTask<IReadOnlyList<AtriumAuditLogChangeRecord>> GetChangesAsync(
        long auditLogId,
        CancellationToken cancellationToken = default);

    /// <summary>Lists the service calls recorded for one entry, in the order they were added.</summary>
    ValueTask<IReadOnlyList<AtriumAuditLogActionRecord>> GetActionsAsync(
        long auditLogId,
        CancellationToken cancellationToken = default);

    /// <summary>Lists the errors recorded for one entry, outermost exception first.</summary>
    ValueTask<IReadOnlyList<AtriumAuditLogErrorRecord>> GetErrorsAsync(
        long auditLogId,
        CancellationToken cancellationToken = default);
}
