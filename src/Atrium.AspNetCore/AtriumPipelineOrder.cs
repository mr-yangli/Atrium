namespace Atrium.AspNetCore;

/// <summary>
/// The positions every pipeline contributor measures itself against.
/// </summary>
/// <remarks>
/// Spaced by a hundred so a host contributor can sit between two framework ones without either side
/// moving. The sequence is that of the design's §6.2, and each step depends on the previous one.
/// </remarks>
public static class AtriumPipelineOrder
{
    /// <summary>
    /// Forwarded headers: the very first step, because everything downstream trusts the caller address it
    /// produces — rate-limit partition, anonymous idempotency partition, the audit row's remote ip.
    /// </summary>
    public const int ForwardedHeaders = 50;

    /// <summary>
    /// Correlation: adopted before anything can fail, so the identifier is on the response even when
    /// authentication or the exception handler ends the request.
    /// </summary>
    public const int Correlation = 60;

    /// <summary>Authentication: nothing downstream may trust the principal before this.</summary>
    public const int Authentication = 100;

    /// <summary>Tenant resolution: reads the tenant claim and needs the verified principal.</summary>
    public const int TenantResolution = 200;

    /// <summary>Authorization: refuses a request before it costs a rate-limit slot or an audit row.</summary>
    public const int Authorization = 300;

    /// <summary>Rate limiting: rejects cheaply, before any body is buffered.</summary>
    public const int RateLimiting = 400;

    /// <summary>Payload protection: decrypts, so later steps see plaintext.</summary>
    public const int PayloadProtection = 500;

    /// <summary>Audit logging: records the request under its resolved actor and tenant.</summary>
    public const int AuditLogging = 600;

    /// <summary>Idempotency: fingerprints the decrypted request and owns the transaction.</summary>
    public const int Idempotency = 700;

    /// <summary>Exception handler: innermost, so a handled failure can be replayed.</summary>
    public const int ExceptionHandler = 800;

    /// <summary>API documentation: last, because it only maps endpoints.</summary>
    public const int OpenApi = 900;
}
