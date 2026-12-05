using Microsoft.AspNetCore.Builder;
using Atrium.AspNetCore.RateLimiting;

namespace Atrium.AspNetCore;

/// <summary>
/// Adds the rate limiter whenever the host registered Atrium rate limit policies.
/// </summary>
public sealed class RateLimitingPipelineContributor : IAtriumPipelineContributor
{
    /// <inheritdoc />
    public int Order => AtriumPipelineOrder.RateLimiting;

    /// <inheritdoc />
    public void Configure(AtriumPipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsEnabled(context.Options.UseRateLimiter, typeof(AtriumRateLimitingAnchor)))
        {
            context.Application.UseAtriumRateLimiter();
        }
    }
}
