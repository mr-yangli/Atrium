using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Motte.Security;

namespace Motte.AspNetCore;

/// <summary>
/// Adopts the caller's correlation identifier for the whole request and echoes it back on the response.
/// </summary>
/// <remarks>
/// <para>
/// The identifier is only useful if every component in the flow sees the same one. Resolving it lazily per
/// consumer means the audit row, the exception log, and the response the client received can each carry a
/// different value, which is the moment a support thread stops being answerable.
/// </para>
/// <para>
/// The response header is written before anything is sent, so the client can quote an id for a request that
/// failed without a body. It survives the failure even though the error path resets the response:
/// <see cref="Motte.AspNetCore.Http.MotteApiResponseWriter"/> writes it from this provider instead of
/// relying on the header set here, which the exception handler clears before that point.
/// </para>
/// </remarks>
public sealed class CorrelationPipelineContributor : IMottePipelineContributor
{
    /// <summary>Header the caller may supply and the response always echoes.</summary>
    public const string HeaderName = "X-Correlation-Id";

    /// <inheritdoc />
    public int Order => MottePipelineOrder.Correlation;

    /// <inheritdoc />
    public void Configure(MottePipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.IsEnabled(context.Options.UseCorrelation, typeof(IMotteCorrelationIdProvider)))
        {
            return;
        }

        context.Application.Use(next => async httpContext =>
        {
            var provider = httpContext.RequestServices.GetService<IMotteCorrelationIdProvider>();
            if (provider is null)
            {
                await next(httpContext).ConfigureAwait(false);
                return;
            }

            // A malformed header must not be able to inject a control character into a response header.
            var offered = httpContext.Request.Headers[HeaderName];
            var incoming = offered.Count == 0 ? null : offered.ToString();
            if (incoming is not null
                && (incoming.Length > 128 || incoming.Any(static character => character is '\r' or '\n' or '\0')))
            {
                incoming = null;
            }

            using (provider.Change(incoming))
            {
                // Set before the body, because headers cannot be added once the response has started.
                httpContext.Response.Headers[HeaderName] = provider.CorrelationId;
                await next(httpContext).ConfigureAwait(false);
            }
        });
    }
}
