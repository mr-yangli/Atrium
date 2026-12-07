using Microsoft.AspNetCore.Http;
using Motte.AspNetCore.Http;
using Motte.Authorization;

namespace Motte.AspNetCore.HttpApi;

/// <summary>
/// The single rule for what an endpoint that asked to keep its refusal actually keeps.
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
}
