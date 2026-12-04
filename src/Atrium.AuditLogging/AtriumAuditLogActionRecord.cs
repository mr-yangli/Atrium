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
    /// <summary>QuickId assigned identifier.</summary>
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    /// <inheritdoc />
    public long? TenantId { get; set; }

    /// <summary>Root row this call belongs to.</summary>
    public long AuditLogId { get; set; }

    /// <summary>Full name of the service type the call was made on, when known.</summary>
    [StringLength(256)]
    public string? ServiceName { get; set; }

    /// <summary>Method or route that ran.</summary>
    [StringLength(128)]
    public string? MethodName { get; set; }

    /// <summary>Parameters as JSON, redacted; a dropped name is kept with a null value.</summary>
    [StringLength(4096)]
    public string? ParametersJson { get; set; }

    /// <summary>UTC instant the call was recorded.</summary>
    public DateTime ExecutionTime { get; set; }

    /// <summary>Elapsed time of this call, when the caller supplied it.</summary>
    public int DurationMilliseconds { get; set; }
}
