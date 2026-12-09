using QuickSql.Metadata;
using Motte.Data;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Motte.AuditLogging;

/// <summary>One completed operation, with the changes it produced linked by identifier.</summary>
[Table("MotteAuditLog")]
[Index(nameof(TenantId), nameof(ExecutionTime))]
[Index(nameof(Application), nameof(ExecutionTime))]
[Index(nameof(ActorId))]
[Index(nameof(CorrelationId))]
public sealed class MotteAuditLogRecord : ITenantEntity
{
    /// <summary>QuickId assigned identifier, reserved before the write so change rows can point at it.</summary>
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    /// <inheritdoc />
    public long? TenantId { get; set; }

    /// <summary>Which application wrote this entry, so several apps can share one table.</summary>
    [StringLength(64)]
    public string? Application { get; set; }

    /// <summary>Authenticated subject identifier, or null for anonymous and system-initiated work.</summary>
    [StringLength(64)]
    public string? ActorId { get; set; }

    /// <summary>
    /// Module-supplied facts as JSON, written by <see cref="IMotteAuditLogContributor"/> implementations: the
    /// business key of the operation, a job name, an external correlation. Kept as one column instead of one
    /// per module because the point is that a module can record what matters to it without a migration. It is
    /// not redacted by name, since the writer cannot know the names a module invents — put no secret in here.
    /// </summary>
    [StringLength(2048)]
    public string? ExtraProperties { get; set; }

    /// <summary>Display name at the time of the operation. A label, not a foreign key: it must survive the account being renamed or deleted.</summary>
    [StringLength(64)]
    public string? ActorName { get; set; }

    /// <summary>What was attempted, named by the application rather than by a route.</summary>
    [Required]
    [StringLength(128)]
    public string Action { get; set; } = string.Empty;

    /// <summary>One of <c>success</c>, <c>failure</c>, or <c>denied</c>.</summary>
    [Required]
    [StringLength(16)]
    public string Result { get; set; } = MotteAuditResult.Success;

    /// <summary>Ties this row to log entries and events of the same operation. Indexed, because the investigation usually starts from it.</summary>
    [StringLength(64)]
    public string? CorrelationId { get; set; }

    /// <summary>UTC instant the operation began.</summary>
    public DateTime ExecutionTime { get; set; }

    /// <summary>Elapsed time from start to completion.</summary>
    public int DurationMilliseconds { get; set; }

    /// <summary>
    /// The failure text the application supplied, capped and passed through
    /// <see cref="IMotteAuditValueRedactor.SummarizeText"/>.
    /// </summary>
    /// <remarks>
    /// A stack trace is a separate column behind its own switch, and this one is not: what lands here is the
    /// message, which is as clean as whoever threw it wrote. Nothing scrubs a credential a library
    /// interpolated into its own error text — an audit row is a copy of what the application knew. A host
    /// that cannot keep that replaces <see cref="IMotteAuditValueRedactor"/>, which is the extension point
    /// for exactly this.
    /// </remarks>
    [StringLength(512)]
    public string? FailureMessage { get; set; }

    /// <summary>Host that recorded the operation, for locating a node in a multi-instance deployment.</summary>
    [StringLength(128)]
    public string? MachineName { get; set; }

    /// <summary>Request side, when the operation arrived over HTTP.</summary>
    [StringLength(8)]
    public string? HttpMethod { get; set; }

    /// <summary>Path and query string; the query is redacted before it is stored.</summary>
    [StringLength(1024)]
    public string? Url { get; set; }

    /// <summary>Response status when the operation was an HTTP request. Null for jobs and message consumers, and for requests whose row predates completion.</summary>
    public int? HttpStatusCode { get; set; }

    /// <summary>Remote address as the host reported it, which behind a proxy depends on forwarded-headers configuration.</summary>
    [StringLength(64)]
    public string? ClientIpAddress { get; set; }

    /// <summary>User agent, truncated to the column width.</summary>
    [StringLength(512)]
    public string? BrowserUserAgent { get; set; }

    /// <summary>
    /// Response body, only present when capture is on, the content type is allowed, and the path is not
    /// excluded. <see cref="ResponseCaptured"/> distinguishes an empty body from a body that was skipped.
    /// </summary>
    [StringLength(5120)]
    public string? ResponseBody { get; set; }

    /// <summary>Whether the response body was stored. Distinguishes a captured empty body from one skipped by policy.</summary>
    public bool ResponseCaptured { get; set; }
}
