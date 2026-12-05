namespace Atrium.AspNetCore;

/// <summary>
/// Toggles for the request pipeline built by <c>UseAtriumPipeline()</c>.
/// </summary>
/// <remarks>
/// <para>
/// Every member is bound from <c>Atrium:AspNetCore</c>, so turning a middleware on or off is a
/// configuration change. The order is fixed and is the one the design documents (§6.2), because most of
/// it is a security argument rather than a preference: tenant resolution needs the authenticated
/// principal, payload protection must precede idempotency so the fingerprint is taken over plaintext.
/// </para>
/// <para>
/// A <see langword="null"/> switch means "use it when the host registered what it needs", so a host that
/// adds a module gets its middleware without saying so twice.
/// </para>
/// </remarks>
public sealed class AtriumAspNetCoreOptions
{
    /// <summary>Configuration section this type is bound from.</summary>
    public const string SectionName = "Atrium:AspNetCore";

    /// <summary>
    /// Gets or sets whether endpoint routing is added at the head of the pipeline. Leave it on unless the
    /// host adds <c>UseRouting</c> itself; generated endpoints need routing before anything that inspects
    /// endpoint metadata.
    /// </summary>
    public bool UseRouting { get; set; } = true;

    /// <summary>
    /// Gets or sets whether the request's correlation identifier is adopted for the whole flow and echoed on
    /// the response. Null runs it whenever a provider is registered, which <c>Atrium.Security</c> always is.
    /// </summary>
    public bool? UseCorrelation { get; set; }

    /// <summary>
    /// Whether and from whom <c>X-Forwarded-*</c> headers are trusted. Off unless the host names the proxy,
    /// because a forwarded header is a claim the client makes, not a fact the transport observed.
    /// </summary>
    public AtriumForwardedHeadersOptions ForwardedHeaders { get; set; } = new();

    /// <summary>
    /// Gets or sets whether the authentication middleware runs. Null uses it whenever at least one
    /// authentication scheme is registered, so a host without sign-in pays nothing for the branch.
    /// </summary>
    public bool? UseAuthentication { get; set; }

    /// <summary>
    /// Gets or sets whether the request's tenant is resolved and applied. Null uses it whenever a tenant
    /// resolver is registered.
    /// </summary>
    public bool? UseTenantResolution { get; set; }

    /// <summary>
    /// Gets or sets whether the authorization middleware runs. Null uses it whenever authorization services
    /// are registered, which every ASP.NET Core host has.
    /// </summary>
    public bool? UseAuthorization { get; set; }

    /// <summary>
    /// Gets or sets whether the rate limiter runs. Null uses it whenever the host registered Atrium rate
    /// limit policies; a host that configures ASP.NET Core's limiter directly adds
    /// <c>UseAtriumRateLimiter()</c> itself or sets this to <see langword="true"/>.
    /// </summary>
    public bool? UseRateLimiter { get; set; }

    /// <summary>
    /// Gets or sets whether encrypted payloads are processed. Null uses it whenever a payload key provider
    /// is registered.
    /// </summary>
    public bool? UsePayloadProtection { get; set; }

    /// <summary>
    /// Gets or sets whether requests are audited. Null uses it whenever an audit log writer is registered.
    /// </summary>
    public bool? UseAuditLogging { get; set; }

    /// <summary>
    /// Gets or sets whether idempotency keys are honoured. Null uses it whenever an idempotency store is
    /// registered.
    /// </summary>
    public bool? UseIdempotency { get; set; }

    /// <summary>
    /// Gets or sets whether the envelope exception handler closes the pipeline, so a handled failure can
    /// still be stored and replayed by the idempotency middleware around it.
    /// </summary>
    public bool UseExceptionHandler { get; set; } = true;

    /// <summary>
    /// Gets or sets whether a second exception handler opens the pipeline. Off by default: it only matters
    /// for failures in the few components that run before routing, which none of the Atrium middleware do.
    /// </summary>
    public bool UseOuterExceptionHandler { get; set; }

    /// <summary>
    /// Gets or sets when the OpenAPI document and the Scalar UI are mapped. Only the
    /// <c>Atrium.AspNetCore.Scalar</c> package contributes them, so a host without it is unaffected.
    /// </summary>
    /// <remarks>
    /// Development by default: the document describes every endpoint, including the ones that refuse
    /// anonymous callers, and an exposed production document is a map an attacker did not have to draw.
    /// </remarks>
    public AtriumOpenApiMode OpenApi { get; set; } = AtriumOpenApiMode.Development;

    /// <summary>
    /// Resolves a tri-state switch: the host's explicit choice, otherwise whether the feature's service is
    /// registered.
    /// </summary>
    internal static bool IsEnabled(bool? choice, bool registered)
        => choice ?? registered;
}
