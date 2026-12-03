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
}
