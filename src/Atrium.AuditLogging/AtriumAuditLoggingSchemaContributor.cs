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

/// <summary>Contributes the audit tables to schema synchronization.</summary>
public sealed class AtriumAuditLoggingSchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(QuickSqlOrm orm)
    {
        orm.Schemas.Contract<AtriumAuditLogRecord>();
        orm.Schemas.Contract<AtriumAuditLogChangeRecord>();
    }
}
