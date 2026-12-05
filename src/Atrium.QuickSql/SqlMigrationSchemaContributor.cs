using QuickSql;

namespace Atrium.QuickSql;

/// <summary>Makes sure the table that records SQL migrations exists before the first script is applied.</summary>
public sealed class SqlMigrationSchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(QuickSqlOrm orm) => orm.Schemas.Contract<AtriumSqlMigrationRun>();
}
