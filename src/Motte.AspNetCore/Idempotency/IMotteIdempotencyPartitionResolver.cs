using Microsoft.AspNetCore.Http;

namespace Motte.AspNetCore.Idempotency;

/// <summary>Resolves the trusted subject/tenant partition used to isolate idempotency keys.</summary>
public interface IMotteIdempotencyPartitionResolver
{
    /// <summary>Returns a stable partition key derived from verified request state.</summary>
    ValueTask<string> ResolvePartitionAsync(HttpContext httpContext, CancellationToken cancellationToken);
}
