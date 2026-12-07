using Microsoft.AspNetCore.Builder;

namespace Motte.AspNetCore.AuditLogging;

/// <summary>Pipeline registration for request auditing.</summary>
public static class MotteAuditLoggingApplicationBuilderExtensions
{
    /// <summary>
    /// Records one audit entry per request: URL, method, status, duration, redacted parameters, and the
    /// response body when <c>CaptureResponses</c> is on.
    /// </summary>
    /// <remarks>
    /// Call this <b>after</b> <c>UseMotteTenantResolution</c> and <c>UseAuthorization</c>, so the actor and
    /// tenant written on the row are the ones the request actually executed under. Endpoints marked with
    /// <c>[DisableMotteAuditing]</c>, and paths matching <c>IgnoredUrlPrefixes</c>, are skipped.
    /// </remarks>
    /// <param name="application">The application builder.</param>
    public static IApplicationBuilder UseMotteAuditLogging(this IApplicationBuilder application)
    {
        ArgumentNullException.ThrowIfNull(application);
        return application.UseMiddleware<MotteAuditLoggingMiddleware>();
    }
}
