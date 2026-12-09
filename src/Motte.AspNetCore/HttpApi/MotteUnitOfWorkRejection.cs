using System.Data;
using Microsoft.AspNetCore.Http;
using Motte.AspNetCore.Http;
using Motte.Authorization;
using Motte.Uow;

namespace Motte.AspNetCore.HttpApi;

/// <summary>
/// The rules a unit-of-work boundary follows, whichever of the two components owns it.
/// </summary>
/// <remarks>
/// A unit of work has two possible owners on the way to an endpoint: the generated-endpoint filter, and the
/// idempotency middleware when it opened the boundary first so the stored response commits with the business
/// write. Both must settle a refusal the same way, or the security record a login endpoint wrote before
/// refusing disappears depending on which component happened to be in charge.
/// </remarks>
internal static class MotteUnitOfWorkRejection
{
    /// <summary>
    /// Whether the endpoint declared that a refusal keeps what it recorded, and this failure is such a
    /// refusal: a client error the application raised on purpose, not a fault nobody chose.
    /// </summary>
    internal static bool KeepsRecordedWork(HttpContext context, Exception failure)
        => failure is MotteHttpException { StatusCode: < 500 } or MotteForbiddenException
            && context.GetEndpoint()?.Metadata.GetMetadata<MotteUnitOfWorkAttribute>()?.CommitOnRejection == true;

    /// <summary>
    /// The boundary an endpoint asked for: its attribute wins, then the configured convention.
    /// </summary>
    /// <remarks>
    /// Shared because a boundary has two possible owners — the endpoint filter, and the idempotency
    /// middleware when it opens one first so the stored response commits with the business write. Only the
    /// filter used to read the metadata, so an idempotent endpoint silently lost its declared isolation
    /// level, its <c>Transaction = Disabled</c>, and the host's <c>Motte:HttpApi</c> convention.
    /// </remarks>
    internal static MotteUnitOfWorkOptions ResolveBoundary(
        MotteHttpApiOptions settings,
        HttpContext context)
    {
        var metadata = context.GetEndpoint()?.Metadata.GetMetadata<MotteUnitOfWorkAttribute>();
        var transaction = metadata?.Transaction ?? MotteUnitOfWorkTransaction.Inherited;
        return new MotteUnitOfWorkOptions
        {
            IsTransactional = transaction switch
            {
                MotteUnitOfWorkTransaction.Enabled => true,
                MotteUnitOfWorkTransaction.Disabled => false,
                _ => settings.TransactionBehavior switch
                {
                    MotteUnitOfWorkTransactionBehavior.Enabled => true,
                    MotteUnitOfWorkTransactionBehavior.Disabled => false,
                    _ => context.Request.Method is not ("GET" or "HEAD" or "OPTIONS"),
                },
            },
            IsolationLevel = metadata is { } declared
                ? ToIsolationLevel(declared.Isolation) ?? settings.IsolationLevel
                : settings.IsolationLevel,
        };
    }

    /// <summary>
    /// Maps the declared level, whose values match <see cref="IsolationLevel"/> by design, so an unnamed
    /// level leaves the configured one in place.
    /// </summary>
    static IsolationLevel? ToIsolationLevel(MotteUnitOfWorkIsolation isolation)
        => isolation == MotteUnitOfWorkIsolation.Default ? null : (IsolationLevel)isolation;
}
