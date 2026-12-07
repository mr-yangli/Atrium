using Motte.AspNetCore.Idempotency;
using Motte.Idempotency;
using Microsoft.AspNetCore.Builder;

namespace Motte.AspNetCore;

/// <summary>
/// Adds idempotency handling whenever an idempotency store is registered.
/// </summary>
/// <remarks>
/// A host that wires the QuickSql store is opting in; asking it to add the middleware as well would be the
/// kind of second line that is forgotten until an endpoint replays nothing. The middleware itself ignores
/// every endpoint not marked idempotent.
/// </remarks>
public sealed class IdempotencyPipelineContributor : IMottePipelineContributor
{
    /// <inheritdoc />
    public int Order => MottePipelineOrder.Idempotency;

    /// <inheritdoc />
    public void Configure(MottePipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsEnabled(context.Options.UseIdempotency, typeof(IMotteIdempotencyStore)))
        {
            context.Application.UseMotteIdempotency();
        }
    }
}
