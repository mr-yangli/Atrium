using Microsoft.Extensions.DependencyInjection.Extensions;
using Motte.Modularity;
using Motte.QuickSql;
using Motte.Uow;

namespace Motte.Idempotency.QuickSql;

/// <summary>Registers the QuickSql idempotency store and its entity schema contribution.</summary>
/// <remarks>
/// Completion records join the ambient unit of work when one is active, so the idempotency middleware
/// can commit them together with the endpoint's business writes.
/// </remarks>
[DependsOn(typeof(MotteQuickSqlModule), typeof(MotteUowModule))]
public sealed class MotteIdempotencyQuickSqlModule : MotteModule
{
    /// <inheritdoc />
    public override void ConfigureServices(MotteModuleContext context)
    {
        context.Services.TryAddSingleton(TimeProvider.System);
        context.Services.TryAddScoped<IMotteIdempotencyStore, MotteQuickSqlIdempotencyStore>();
    }
}
