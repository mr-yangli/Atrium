using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuickSql;
using Spark.Idempotency;
using Spark.Modularity;
using Spark.QuickSql;
using Spark.Uow;

namespace Spark.Idempotency.QuickSql;

/// <summary>Registers the QuickSql idempotency store and its entity schema contribution.</summary>
/// <remarks>
/// Completion records join the ambient unit of work when one is active, so the idempotency middleware
/// can commit them together with the endpoint's business writes.
/// </remarks>
[DependsOn(typeof(SparkQuickSqlModule), typeof(SparkUowModule))]
public sealed class SparkIdempotencyQuickSqlModule : SparkModule
{
    /// <inheritdoc />
    public override void ConfigureServices(SparkModuleContext context)
    {
        context.Services.TryAddSingleton(TimeProvider.System);
        context.Services.TryAddScoped<ISparkIdempotencyStore, SparkQuickSqlIdempotencyStore>();
        context.Services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IQuickSqlSchemaContributor, IdempotencySchemaContributor>());
    }
}

/// <summary>Tells the DbMigrator that the idempotency table belongs to this module.</summary>
public sealed class IdempotencySchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(QuickSqlOrm orm) => orm.Schemas.Contract<SparkIdempotencyRecord>();
}
