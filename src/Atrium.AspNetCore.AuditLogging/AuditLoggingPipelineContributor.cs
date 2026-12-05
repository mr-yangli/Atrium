using Atrium.AuditLogging;
using Microsoft.AspNetCore.Builder;

namespace Atrium.AspNetCore.AuditLogging;

/// <summary>
/// Adds request auditing whenever an audit log writer is registered.
/// </summary>
/// <remarks>
/// Putting the audit module in the graph is the host's whole opt-in: the middleware that captures the HTTP
/// side of an audit row follows it. It runs after tenant resolution and authorization, so the actor and
/// tenant on the row are the ones the request actually ran under, and a request refused by authorization
/// never produces a row.
/// </remarks>
public sealed class AuditLoggingPipelineContributor : IAtriumPipelineContributor
{
    /// <inheritdoc />
    public int Order => AtriumPipelineOrder.AuditLogging;

    /// <inheritdoc />
    public void Configure(AtriumPipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsEnabled(context.Options.UseAuditLogging, typeof(IAtriumAuditLogWriter)))
        {
            context.Application.UseAtriumAuditLogging();
        }
    }
}
