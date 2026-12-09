using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using QuickSql.Metadata;
using Motte.Data;

namespace Motte.QuickSql;

/// <summary>
/// One row per named periodic job, holding which instance may run it until when.
/// </summary>
/// <remarks>
/// The table exists so several instances of one deployment do not each perform the same cleanup on the same
/// rows. Nothing about the work itself is stored here: the row is a mutex whose holder cannot be trusted to
/// release it, because the process holding it may have been killed mid-pass, so expiry does the releasing.
/// </remarks>
[Table("MotteRetentionLease")]
public sealed class MotteRetentionLease
{
    /// <summary>What the lease guards, which is the only key this table needs.</summary>
    // Declared twice, as on the other string-keyed framework tables: [MaxLength] is the validation meaning,
    // [QuickColumn(Length)] is the layer the primary-key DDL path reads. With the annotation alone MySQL
    // receives "Name TEXT NOT NULL … PRIMARY KEY (Name)" and refuses the CREATE (docs/todo.md, live targets
    // 2026-12-07), which would leave this table unbuildable in exactly the deployments that need it.
    [Key]
    [MaxLength(64)]
    [QuickColumn(IsIdentity = TriState.No, Length = 64)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Per-instance token chosen when the lease was taken, so a late release cannot free a lease another instance now holds.</summary>
    [MaxLength(64)]
    public string Owner { get; set; } = string.Empty;

    /// <summary>UTC instant the lease stops protecting the work, after which any instance may take it.</summary>
    public DateTime ExpiresAt { get; set; }
}
