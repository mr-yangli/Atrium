using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuickSql;
using Atrium.Idempotency;
using Atrium.Modularity;
using Atrium.QuickSql;
using Atrium.Uow;

namespace Atrium.Idempotency.QuickSql;

/// <summary>Tells the DbMigrator that the idempotency table belongs to this module.</summary>
public sealed class IdempotencySchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(QuickSqlOrm orm) => orm.Schemas.Contract<AtriumIdempotencyRecord>();
}
