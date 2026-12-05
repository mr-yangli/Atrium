using System.Data;
using Microsoft.Extensions.Options;
using QuickSql;
using Atrium.QuickSql;

namespace Atrium.AuditLogging;

/// <summary>Deletes audit logs, with their change, action, and error rows, after the configured retention.</summary>
/// <remarks>
/// Audit logs are the one kind of data Atrium never deletes on its own: the participant removes nothing
/// until <see cref="AtriumRetentionOptions.AuditLogRetention"/> is set. When it is, a batch of roots is
/// selected by age and removed together with its children in one transaction, so an interrupted batch
/// cannot leave child rows pointing at a root that no later run will select.
/// </remarks>
public sealed class AtriumAuditLogRetentionParticipant(
    IOptions<AtriumRetentionOptions> options,
    IOptions<AtriumAuditLoggingOptions> auditOptions) : IAtriumRetentionParticipant
{
    /// <inheritdoc />
    public string Name => "audit-logs";

    // The stored column is 64 characters and the writer truncates the same way, so a longer configured name
    // has to be compared as the value it was written as.
    string Application()
    {
        var name = auditOptions.Value.ResolveApplicationName();
        return name.Length <= 64 ? name : name[..64];
    }

    /// <inheritdoc />
    public async ValueTask<int> PurgeAsync(
        IAtriumCrossTenantSession session,
        DateTime utcNow,
        int batchSize,
        CancellationToken cancellationToken)
    {
        if (options.Value.AuditLogRetention is not { } retention)
        {
            return 0;
        }

        var cutoff = utcNow - retention;
        var orm = session.Orm;

        // This application's rows only. Several applications may share one table, and the one that asked for
        // a retention has no authority over a neighbour that chose to keep its trail forever.
        var application = Application();
        var keys = await orm.Select<AtriumAuditLogRecord>()
            .Where(record => record.Application == application && record.ExecutionTime < cutoff)
            .OrderBy(record => record.ExecutionTime)
            .Take(batchSize)
            .Select(record => record.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (keys.Count == 0)
        {
            return 0;
        }

        // An explicit transaction rather than ExecuteInTransactionAsync, which reports a failure in its
        // result instead of raising: a batch that failed would then count as nothing removed, and nothing
        // would say so.
        using var transaction = orm.BeginTransaction(IsolationLevel.ReadCommitted);

        // Children first. If the batch is cut short after this point nothing is left pointing at a deleted
        // root, and the transaction makes that exact rather than merely likely.
        await orm.Delete<AtriumAuditLogChangeRecord>()
            .Where(change => keys.Contains(change.AuditLogId))
            .ExecuteAffrowsAsync(cancellationToken)
            .ConfigureAwait(false);
        await orm.Delete<AtriumAuditLogActionRecord>()
            .Where(action => keys.Contains(action.AuditLogId))
            .ExecuteAffrowsAsync(cancellationToken)
            .ConfigureAwait(false);
        await orm.Delete<AtriumAuditLogErrorRecord>()
            .Where(error => keys.Contains(error.AuditLogId))
            .ExecuteAffrowsAsync(cancellationToken)
            .ConfigureAwait(false);

        // The cutoff is repeated on the delete: the selected rows cannot grow younger, but a delete is
        // cheap to make true on its own.
        var removed = await orm.Delete<AtriumAuditLogRecord>()
            .Where(record => keys.Contains(record.Id)
                && record.Application == application
                && record.ExecutionTime < cutoff)
            .ExecuteAffrowsAsync(cancellationToken)
            .ConfigureAwait(false);
        transaction.Commit();
        return removed;
    }
}
