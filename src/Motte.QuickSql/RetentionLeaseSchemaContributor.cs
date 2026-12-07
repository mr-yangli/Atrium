using QuickSql;

namespace Motte.QuickSql;

/// <summary>Tells schema tooling that the lease row for the retention pass belongs to this module.</summary>
public sealed class RetentionLeaseSchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(QuickSqlOrm orm) => orm.Schemas.Contract<MotteRetentionLease>();
}
