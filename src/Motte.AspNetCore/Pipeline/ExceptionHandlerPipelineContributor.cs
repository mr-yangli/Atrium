using Microsoft.AspNetCore.Builder;

namespace Motte.AspNetCore;

/// <summary>
/// Closes the pipeline with the envelope exception handler.
/// </summary>
/// <remarks>
/// It sits inside everything else so that a failure the application service raised is caught here, after
/// the idempotency middleware has seen the same exception and released its key, and after the audit
/// middleware has recorded the request as failed.
/// </remarks>
public sealed class ExceptionHandlerPipelineContributor : IMottePipelineContributor
{
    /// <inheritdoc />
    public int Order => MottePipelineOrder.ExceptionHandler;

    /// <inheritdoc />
    public void Configure(MottePipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Options.UseExceptionHandler)
        {
            context.Application.UseMotteExceptionHandler();
        }
    }
}
