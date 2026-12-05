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
        var requested = context.Options.UseAuditLogging;
        if (requested == false)
        {
            return;
        }

        if (!context.IsResolvable(typeof(IAtriumAuditLogWriter)))
        {
            if (requested == true)
            {
                throw new InvalidOperationException(
                    "Audit logging is enabled but its writer cannot be built. The audit store needs a "
                    + "database: register QuickSql, or set Atrium:AspNetCore:AuditLogging to false.");
            }

            context.NoteUnavailable(
                "audit logging",
                "its writer cannot be built in this host (a referenced package is not a configured one)");
            return;
        }

        context.Application.UseAtriumAuditLogging();
    }
}
