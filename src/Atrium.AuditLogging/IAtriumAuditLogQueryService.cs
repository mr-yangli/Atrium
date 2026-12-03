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
