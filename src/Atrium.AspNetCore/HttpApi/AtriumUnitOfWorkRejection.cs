using Microsoft.AspNetCore.Http;
using Atrium.AspNetCore.Http;
using Atrium.Authorization;

namespace Atrium.AspNetCore.HttpApi;

/// <summary>
/// The single rule for what an endpoint that asked to keep its refusal actually keeps.
/// </summary>
/// <remarks>
/// A unit of work has two possible owners on the way to an endpoint: the generated-endpoint filter, and the
/// idempotency middleware when it opened the boundary first so the stored response commits with the business
/// write. Both must settle a refusal the same way, or the security record a login endpoint wrote before
/// refusing disappears depending on which component happened to be in charge.
/// </remarks>
internal static class AtriumUnitOfWorkRejection
{
    /// <summary>
    /// Whether the endpoint declared that a refusal keeps what it recorded, and this failure is such a
    /// refusal: a client error the application raised on purpose, not a fault nobody chose.
    /// </summary>
    internal static bool KeepsRecordedWork(HttpContext context, Exception failure)
        => failure is AtriumHttpException { StatusCode: < 500 } or AtriumForbiddenException
            && context.GetEndpoint()?.Metadata.GetMetadata<AtriumUnitOfWorkAttribute>()?.CommitOnRejection == true;
}
