namespace Atrium.AspNetCore;

/// <summary>
/// Marks that the host registered its rate limit policies through Atrium.
/// </summary>
/// <remarks>
/// <para>
/// The rate limiter's own registrations are indistinguishable from "ASP.NET Core services are present", so
/// this marker is what lets the pipeline add the middleware exactly when the host opted in. It is never
/// resolved by anything; only its presence matters.
/// </para>
/// <para>
/// Internal so the convention scan, which only reads public types, never registers it as a service by
/// itself. It is added by <c>AddAtriumRateLimiting</c> and nowhere else.
/// </para>
/// </remarks>
internal sealed class AtriumRateLimitingAnchor;
