using QuickSql;

namespace Motte.QuickSql;

/// <summary>Tells the DbMigrator that the version record table belongs to the data module.</summary>
public sealed class DataSeedVersionSchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(QuickSqlOrm orm) => orm.Schemas.Contract<MotteDataSeedVersion>();
}
