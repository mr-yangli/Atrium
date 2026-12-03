using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuickSql;
using Atrium.Idempotency;
using Atrium.Modularity;
using Atrium.QuickSql;
using Atrium.Uow;

namespace Atrium.Idempotency.QuickSql;

/// <summary>Registers the QuickSql idempotency store and its entity schema contribution.</summary>
/// <remarks>
/// Completion records join the ambient unit of work when one is active, so the idempotency middleware
/// can commit them together with the endpoint's business writes.
/// </remarks>
[DependsOn(typeof(AtriumQuickSqlModule), typeof(AtriumUowModule))]
public sealed class AtriumIdempotencyQuickSqlModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        context.Services.TryAddSingleton(TimeProvider.System);
        context.Services.TryAddScoped<IAtriumIdempotencyStore, AtriumQuickSqlIdempotencyStore>();
        context.Services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IQuickSqlSchemaContributor, IdempotencySchemaContributor>());
    }
}

/// <summary>Tells the DbMigrator that the idempotency table belongs to this module.</summary>
public sealed class IdempotencySchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(QuickSqlOrm orm) => orm.Schemas.Contract<AtriumIdempotencyRecord>();
}
