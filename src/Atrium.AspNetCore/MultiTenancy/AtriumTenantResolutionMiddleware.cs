using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Atrium.AspNetCore.Http;
using Atrium.MultiTenancy;

namespace Atrium.AspNetCore.MultiTenancy;

/// <summary>
/// Applies the resolved tenant to the remainder of the request pipeline.
/// </summary>
/// <remarks>
/// A rejected candidate stops the request instead of continuing in host scope: widening visibility
/// because a tenant value could not be honored would invert the isolation guarantee.
/// </remarks>
public sealed class AtriumTenantResolutionMiddleware(RequestDelegate next)
{
    /// <summary>Stable error code returned when a tenant candidate is refused.</summary>
    public const string RejectedErrorCode = "Tenants.NotPermitted";

    /// <summary>Resolves the request's tenant and makes it ambient for the rest of the pipeline. An untrusted candidate is a hard 403: falling back to the host scope would silently widen what the request can see, which is the opposite of what a failed lookup should mean.</summary>
    public async Task InvokeAsync(
        HttpContext httpContext,
        ITenantResolver resolver,
        ICurrentTenant currentTenant,
        ILogger<AtriumTenantResolutionMiddleware> logger)
    {
        var resolution = await resolver.ResolveAsync(httpContext.RequestAborted).ConfigureAwait(false);
        if (resolution.IsRejected)
        {
            // The client only sees that the tenant was refused; why it was refused stays in the log.
            logger.LogWarning(
                "Tenant request rejected for trace {TraceId} from source {Source}: {Reason}",
                httpContext.TraceIdentifier,
                resolution.Source,
                resolution.FailureReason);
            await AtriumApiResponseWriter.WriteFailureAsync(
                httpContext,
                StatusCodes.Status403Forbidden,
                RejectedErrorCode,
                "The requested tenant is not available for this subject.",
                cancellationToken: httpContext.RequestAborted).ConfigureAwait(false);
            return;
        }

        using (currentTenant.Change(resolution.Tenant))
        {
            await next(httpContext).ConfigureAwait(false);
        }
    }
}
