namespace Atrium.AuditLogging;

/// <summary>
/// The HTTP side of an audited operation, recorded by the ASP.NET Core middleware.
/// </summary>
/// <param name="Method">Request method.</param>
/// <param name="Url">Path and query string, already redacted.</param>
/// <param name="StatusCode">Response status, when the pipeline produced one.</param>
/// <param name="ClientIpAddress">Remote address as the host reports it.</param>
/// <param name="BrowserUserAgent">User agent, truncated to the column width on write.</param>
public readonly record struct AtriumAuditRequestInfo(
    string Method,
    string Url,
    int? StatusCode = null,
    string? ClientIpAddress = null,
    string? BrowserUserAgent = null);
