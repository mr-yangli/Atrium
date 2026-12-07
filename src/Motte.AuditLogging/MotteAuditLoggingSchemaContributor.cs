using QuickSql;
using Motte.QuickSql;

namespace Motte.AuditLogging;

/// <summary>Contributes the audit tables to schema synchronization.</summary>
public sealed class MotteAuditLoggingSchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(QuickSqlOrm orm)
    {
        orm.Schemas.Contract<MotteAuditLogRecord>();
        orm.Schemas.Contract<MotteAuditLogActionRecord>();
        orm.Schemas.Contract<MotteAuditLogChangeRecord>();
        orm.Schemas.Contract<MotteAuditLogErrorRecord>();
    }
}
