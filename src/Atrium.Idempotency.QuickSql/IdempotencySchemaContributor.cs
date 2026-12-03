using QuickSql;
using Atrium.QuickSql;

namespace Atrium.Idempotency.QuickSql;

/// <summary>Tells the DbMigrator that the idempotency table belongs to this module.</summary>
public sealed class IdempotencySchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(QuickSqlOrm orm) => orm.Schemas.Contract<AtriumIdempotencyRecord>();
}
