using Microsoft.AspNetCore.Builder;
using Atrium.AspNetCore.MultiTenancy;

namespace Atrium.AspNetCore;

/// <summary>Pipeline registration for tenant resolution.</summary>
public static class AtriumTenantApplicationBuilderExtensions
{
    /// <summary>
    /// Resolves the tenant for each request and makes it the ambient tenant for the rest of the pipeline.
    /// </summary>
    /// <remarks>
    /// Call this <b>after</b> <c>UseAuthentication</c>. Two parts of the decision need the verified
    /// principal: the tenant claim of the token, and membership validation of any header or query string
    /// candidate. Placing it before authentication would let an unverified request pick a tenant.
    /// </remarks>
    /// <param name="application">The application builder.</param>
    public static IApplicationBuilder UseAtriumTenantResolution(this IApplicationBuilder application)
    {
        ArgumentNullException.ThrowIfNull(application);
        return application.UseMiddleware<AtriumTenantResolutionMiddleware>();
    }
}
