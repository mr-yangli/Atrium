using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using QuickSql;
using Atrium.Data;
using Atrium.Id;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.QuickSql;
using Atrium.Security;
using Atrium.Uow;

namespace Atrium.AuditLogging;

/// <inheritdoc />
public sealed class AtriumAuditLogQueryService(
    QuickSqlOrm orm,
    IOptions<AtriumAuditLoggingOptions> options) : IAtriumAuditLogQueryService
{
    public async ValueTask<IReadOnlyList<AtriumAuditLogRecord>> FindAsync(
        AtriumAuditLogQuery filter,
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
        var query = orm.Select<AtriumAuditLogRecord>();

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
            .OrderByDescending(static record => record.ExecutionTime)
            .Skip(filter.Skip)
            .Take(filter.Take)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<AtriumAuditLogChangeRecord>> GetChangesAsync(
        long auditLogId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await orm.Select<AtriumAuditLogChangeRecord>()
            .Where(record => record.AuditLogId == auditLogId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
