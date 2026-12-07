using Microsoft.AspNetCore.Builder;
using Motte.AspNetCore.RateLimiting;

namespace Motte.AspNetCore;

/// <summary>
/// Adds the rate limiter whenever the host registered Motte rate limit policies.
/// </summary>
public sealed class RateLimitingPipelineContributor : IMottePipelineContributor
{
    /// <inheritdoc />
    public int Order => MottePipelineOrder.RateLimiting;

    /// <inheritdoc />
    public void Configure(MottePipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsEnabled(context.Options.UseRateLimiter, typeof(MotteRateLimitingAnchor)))
        {
            context.Application.UseMotteRateLimiter();
        }
    }
}
