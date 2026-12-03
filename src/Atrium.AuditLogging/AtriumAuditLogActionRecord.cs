using QuickSql.Metadata;
using Atrium.Data;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Atrium.AuditLogging;

/// <summary>
/// One call made while an operation ran, carrying its parameters. A request can produce several rows.
/// </summary>
[Table("AtriumAuditLogAction")]
[Index(nameof(AuditLogId))]
public sealed class AtriumAuditLogActionRecord : ITenantEntity
{
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    /// <inheritdoc />
    public long? TenantId { get; set; }

    public long AuditLogId { get; set; }

    /// <summary>Full name of the service type the call was made on, when known.</summary>
    [StringLength(256)]
    public string? ServiceName { get; set; }

    [StringLength(128)]
    public string? MethodName { get; set; }

    /// <summary>Parameters as JSON, redacted; a dropped name is kept with a null value.</summary>
    [StringLength(4096)]
    public string? ParametersJson { get; set; }

    public DateTime ExecutionTime { get; set; }

    public int DurationMilliseconds { get; set; }
}
