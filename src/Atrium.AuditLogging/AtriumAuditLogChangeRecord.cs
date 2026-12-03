using QuickSql.Metadata;
using Atrium.Data;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Atrium.AuditLogging;

/// <summary>One redacted column change belonging to an audit entry.</summary>
[Table("AtriumAuditLogChange")]
[Index(nameof(AuditLogId))]
public sealed class AtriumAuditLogChangeRecord : ITenantEntity
{
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    /// <inheritdoc />
    public long? TenantId { get; set; }

    public long AuditLogId { get; set; }

    [Required]
    [StringLength(128)]
    public string EntityType { get; set; } = string.Empty;

    [StringLength(128)]
    public string? EntityKey { get; set; }

    /// <summary>One of <c>inserted</c>, <c>updated</c>, or <c>deleted</c>.</summary>
    [Required]
    [StringLength(16)]
    public string ChangeType { get; set; } = string.Empty;

    [StringLength(128)]
    public string? PropertyName { get; set; }

    /// <summary>Value the store held, redacted; null for a new row or when only the key was recorded.</summary>
    [StringLength(1024)]
    public string? OriginalValue { get; set; }

    /// <summary>Redacted new value. Both sides are stored so a reviewer can see what changed, not just what it became.</summary>
    [StringLength(1024)]
    public string? NewValue { get; set; }
}
