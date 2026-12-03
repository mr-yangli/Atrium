using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Security.Cryptography;
using System.Text;
using QuickSql;
using Atrium.Data;

namespace Atrium.QuickSql;

/// <summary>Tells the DbMigrator that the version record table belongs to the data module.</summary>
public sealed class DataSeedVersionSchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(QuickSqlOrm orm) => orm.Schemas.Contract<AtriumDataSeedVersion>();
}
