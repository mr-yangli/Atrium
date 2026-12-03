using QuickSql;
using Atrium.QuickSql;

namespace Atrium.AuditLogging;

/// <summary>Contributes the audit tables to schema synchronization.</summary>
public sealed class AtriumAuditLoggingSchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(QuickSqlOrm orm)
    {
        orm.Schemas.Contract<AtriumAuditLogRecord>();
        orm.Schemas.Contract<AtriumAuditLogActionRecord>();
        orm.Schemas.Contract<AtriumAuditLogChangeRecord>();
        orm.Schemas.Contract<AtriumAuditLogErrorRecord>();
    }
}
