using QuickSql.Metadata;
using Atrium.Data;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Atrium.AuditLogging;

/// <summary>One completed operation, with the changes it produced linked by identifier.</summary>
[Table("AtriumAuditLog")]
[Index(nameof(TenantId), nameof(ExecutionTime))]
[Index(nameof(ActorId))]
[Index(nameof(CorrelationId))]
public sealed class AtriumAuditLogRecord : ITenantEntity
{
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    /// <inheritdoc />
    public long? TenantId { get; set; }

    /// <summary>Which application wrote this entry, so several apps can share one table.</summary>
    [StringLength(64)]
    public string? Application { get; set; }

    [StringLength(64)]
    public string? ActorId { get; set; }

    [StringLength(64)]
    public string? ActorName { get; set; }

    /// <summary>What was attempted, named by the application rather than by a route.</summary>
    [Required]
    [StringLength(128)]
    public string Action { get; set; } = string.Empty;

    /// <summary>One of <c>success</c>, <c>failure</c>, or <c>denied</c>.</summary>
    [Required]
    [StringLength(16)]
    public string Result { get; set; } = AtriumAuditResult.Success;

    [StringLength(64)]
    public string? CorrelationId { get; set; }

    public DateTime ExecutionTime { get; set; }

    public int DurationMilliseconds { get; set; }

    /// <summary>Safe failure text; never a stack trace, connection string, or credential.</summary>
    [StringLength(512)]
    public string? FailureMessage { get; set; }

    [StringLength(128)]
    public string? MachineName { get; set; }

    /// <summary>Request side, when the operation arrived over HTTP.</summary>
    [StringLength(8)]
    public string? HttpMethod { get; set; }

    /// <summary>Path and query string; the query is redacted before it is stored.</summary>
    [StringLength(1024)]
    public string? Url { get; set; }

    public int? HttpStatusCode { get; set; }

    [StringLength(64)]
    public string? ClientIpAddress { get; set; }

    [StringLength(512)]
    public string? BrowserUserAgent { get; set; }

    /// <summary>
    /// Response body, only present when capture is on, the content type is allowed, and the path is not
    /// excluded. <see cref="ResponseCaptured"/> distinguishes an empty body from a body that was skipped.
    /// </summary>
    [StringLength(5120)]
    public string? ResponseBody { get; set; }

    public bool ResponseCaptured { get; set; }
}
