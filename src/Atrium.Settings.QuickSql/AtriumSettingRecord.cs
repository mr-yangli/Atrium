using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using QuickSql.Metadata;

namespace Atrium.Settings.QuickSql;

/// <summary>
/// One stored setting override. Rows exist only where something overrode a level, so a new tenant inherits
/// every declared default without a backfill.
/// </summary>
/// <remarks>
/// The owner is a single non-null key rather than two nullable columns: a unique index over nullable columns
/// lets two host rows through (NULL is distinct from NULL), which is exactly the duplicate nobody notices
/// until two nodes disagree.
/// </remarks>
[Table("AtriumSetting")]
[Index(nameof(OwnerKey), nameof(Name), IsUnique = true)]
public sealed class AtriumSettingRecord
{
    /// <summary>QuickId assigned identifier.</summary>
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    /// <summary>Setting name as declared.</summary>
    [Required]
    [StringLength(128)]
    public string Name { get; set; } = string.Empty;

    /// <summary><c>host</c>, <c>t:{tenantId}</c>, or <c>t:{tenantId}:u:{userId}</c>.</summary>
    [Required]
    [StringLength(160)]
    public string OwnerKey { get; set; } = string.Empty;

    /// <summary>Tenant the row belongs to, for the mandatory tenant filter and for reporting.</summary>
    public long? TenantId { get; set; }

    /// <summary>Subject the row belongs to, when the row is a user preference.</summary>
    [StringLength(64)]
    public string? UserId { get; set; }

    /// <summary>Stored text, parsed by the declaration.</summary>
    [Required]
    [StringLength(4096)]
    public string Value { get; set; } = string.Empty;

    /// <summary>UTC instant the override was first written.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC instant of the most recent change, or null if it never changed.</summary>
    public DateTime? ModifiedAt { get; set; }
}
