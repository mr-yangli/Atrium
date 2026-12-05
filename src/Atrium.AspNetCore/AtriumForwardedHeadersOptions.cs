namespace Atrium.AspNetCore;

/// <summary>
/// Whether the pipeline trusts <c>X-Forwarded-*</c> headers, and from whom.
/// </summary>
/// <remarks>
/// <para>
/// Off by default because the headers are ordinary request headers: any client can send them. Turning them
/// on without naming the proxy in front of the service lets a caller claim any origin address, which is
/// worse than not knowing it — the framework then uses that forged value for rate-limit partitions,
/// idempotency partitions, and the audit row's <c>RemoteIp</c>.
/// </para>
/// <para>
/// <see cref="KnownProxies"/> and <see cref="KnownNetworks"/> are the production answer.
/// <see cref="TrustAnyProxy"/> exists for a development box behind no proxy at all, where the only peer is
/// localhost and the alternative is running with a different pipeline than production.
/// </para>
/// </remarks>
public sealed class AtriumForwardedHeadersOptions
{
    /// <summary>Gets or sets whether forwarded headers are applied at all.</summary>
    public bool Enabled { get; set; }

    /// <summary>Exact addresses of the proxies whose headers may be trusted.</summary>
    public List<string> KnownProxies { get; } = [];

    /// <summary>Address ranges in CIDR notation, for a proxy pool whose members are not fixed.</summary>
    public List<string> KnownNetworks { get; } = [];

    /// <summary>
    /// Gets or sets whether any direct peer is trusted. Development only: it makes the reported client
    /// address whatever the caller says it is.
    /// </summary>
    public bool TrustAnyProxy { get; set; }

    /// <summary>
    /// Gets or sets whether <c>X-Forwarded-Proto</c> and <c>X-Forwarded-Host</c> are applied too. Off by
    /// default because an app URL and a scheme are a different trust decision from a client address.
    /// </summary>
    public bool TrustSchemeAndHost { get; set; }
}
