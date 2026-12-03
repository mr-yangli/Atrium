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
/// retention and query path, and it is not a copy of the data: changes store the new value only, redacted
/// and length-capped.
/// </para>
/// </remarks>
public interface IAtriumAuditLogWriter : IAtriumUnitOfWorkParticipant
{
    /// <summary>Names the operation being audited; overrides any previous name in this scope.</summary>
    void SetAction(string action);

    /// <summary>
    /// Writes the buffered entry and changes now. Call this to record a refusal or a failure that never
    /// reaches a commit; otherwise the unit of work flushes it when it saves.
    /// </summary>
    ValueTask SubmitAsync(
        string result = AtriumAuditResult.Success,
        string? failureMessage = null,
        CancellationToken cancellationToken = default);
}
