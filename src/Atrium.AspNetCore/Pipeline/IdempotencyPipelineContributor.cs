using Atrium.AspNetCore.Idempotency;
using Atrium.Idempotency;
using Microsoft.AspNetCore.Builder;

namespace Atrium.AspNetCore;

/// <summary>
/// Adds idempotency handling whenever an idempotency store is registered.
/// </summary>
/// <remarks>
/// A host that wires the QuickSql store is opting in; asking it to add the middleware as well would be the
/// kind of second line that is forgotten until an endpoint replays nothing. The middleware itself ignores
/// every endpoint not marked idempotent.
/// </remarks>
public sealed class IdempotencyPipelineContributor : IAtriumPipelineContributor
{
    /// <inheritdoc />
    public int Order => AtriumPipelineOrder.Idempotency;

    /// <inheritdoc />
    public void Configure(AtriumPipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsEnabled(context.Options.UseIdempotency, typeof(IAtriumIdempotencyStore)))
        {
            context.Application.UseAtriumIdempotency();
        }
    }
}
