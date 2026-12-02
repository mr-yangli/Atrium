using Microsoft.AspNetCore.Http;

namespace Spark.AspNetCore.Idempotency;

/// <summary>Resolves the trusted subject/tenant partition used to isolate idempotency keys.</summary>
public interface ISparkIdempotencyPartitionResolver
{
    /// <summary>Returns a stable partition key derived from verified request state.</summary>
    ValueTask<string> ResolvePartitionAsync(HttpContext httpContext, CancellationToken cancellationToken);
}
