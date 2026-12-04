using QuickSql.Metadata;
using Atrium.Data;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Atrium.AuditLogging;

/// <summary>
/// One error surfaced by an audited operation. A request can produce several rows.
/// </summary>
[Table("AtriumAuditLogError")]
[Index(nameof(AuditLogId))]
public sealed class AtriumAuditLogErrorRecord : ITenantEntity
{
    /// <summary>QuickId assigned identifier.</summary>
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    /// <inheritdoc />
    public long? TenantId { get; set; }

    /// <summary>Root row this error belongs to.</summary>
    public long AuditLogId { get; set; }

    /// <summary>Position within the operation, so ordering survives a query without a timestamp column.</summary>
    public int Ordinal { get; set; }

    /// <summary>Full type name of the exception, recorded when the policy allows it.</summary>
    [StringLength(256)]
    public string? ExceptionType { get; set; }

    /// <summary>Exception message after redaction and length capping.</summary>
    [StringLength(1024)]
    public string? Message { get; set; }

    /// <summary>Stack text, only present when <c>IncludeExceptionStackTrace</c> is on.</summary>
    [StringLength(4096)]
    public string? StackTrace { get; set; }

    /// <summary>Exception <c>Data</c> as JSON, only present when <c>IncludeExceptionData</c> is on.</summary>
    [StringLength(2048)]
    public string? Data { get; set; }
}
