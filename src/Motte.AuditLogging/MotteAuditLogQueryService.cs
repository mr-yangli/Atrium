using Microsoft.Extensions.Options;
using QuickSql;

namespace Motte.AuditLogging;

/// <inheritdoc />
public sealed class MotteAuditLogQueryService(
    QuickSqlOrm orm,
    IOptions<MotteAuditLoggingOptions> options) : IMotteAuditLogQueryService
{
    /// <summary>Returns matching audit entries newest first, with identifier as the tiebreaker so pages cannot repeat or drop a row.</summary>
    public async ValueTask<IReadOnlyList<MotteAuditLogRecord>> FindAsync(
        MotteAuditLogQuery filter,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(filter.Take, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(filter.Skip);
        cancellationToken.ThrowIfCancellationRequested();
        if (!options.Value.IsEnabled)
        {
            return [];
        }

        var from = filter.FromUtc;
        var to = filter.ToUtc;
        var actor = filter.ActorId;
        var action = filter.Action;
        var query = orm.Select<MotteAuditLogRecord>();

        if (from is not null)
        {
            query = query.Where(record => record.ExecutionTime >= from.Value);
        }

        if (to is not null)
        {
            query = query.Where(record => record.ExecutionTime < to.Value);
        }

        if (!string.IsNullOrWhiteSpace(actor))
        {
            query = query.Where(record => record.ActorId == actor);
        }

        if (!string.IsNullOrWhiteSpace(action))
        {
            query = query.Where(record => record.Action == action);
        }

        return await query
            // ExecutionTime alone ties within a burst of writes, which can drop or repeat a row across pages.
            .OrderByDescending(static record => record.ExecutionTime)
            .ThenByDescending(static record => record.Id)
            .Skip(filter.Skip)
            .Take(filter.Take)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Returns the column changes of one entry, in the order they were written.</summary>
    public async ValueTask<IReadOnlyList<MotteAuditLogChangeRecord>> GetChangesAsync(
        long auditLogId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await orm.Select<MotteAuditLogChangeRecord>()
            .Where(record => record.AuditLogId == auditLogId)
            // Insertion order is the property order of the save, and Id is monotonic within a writer.
            .OrderBy(static record => record.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Returns the calls recorded for one entry, in the order they were added.</summary>
    public async ValueTask<IReadOnlyList<MotteAuditLogActionRecord>> GetActionsAsync(
        long auditLogId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await orm.Select<MotteAuditLogActionRecord>()
            .Where(record => record.AuditLogId == auditLogId)
            .OrderBy(static record => record.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Returns the errors recorded for one entry, outermost exception first.</summary>
    public async ValueTask<IReadOnlyList<MotteAuditLogErrorRecord>> GetErrorsAsync(
        long auditLogId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await orm.Select<MotteAuditLogErrorRecord>()
            .Where(record => record.AuditLogId == auditLogId)
            .OrderBy(static record => record.Ordinal)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
