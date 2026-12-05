using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Atrium.Data;

namespace Atrium.QuickSql;

/// <summary>
/// One row per named periodic job, holding which instance may run it until when.
/// </summary>
/// <remarks>
/// The table exists so several instances of one deployment do not each perform the same cleanup on the same
/// rows. Nothing about the work itself is stored here: the row is a mutex whose holder cannot be trusted to
/// release it, because the process holding it may have been killed mid-pass, so expiry does the releasing.
/// </remarks>
[Table("AtriumRetentionLease")]
public sealed class AtriumRetentionLease
{
    /// <summary>What the lease guards, which is the only key this table needs.</summary>
    [Key]
    [MaxLength(64)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Per-instance token chosen when the lease was taken, so a late release cannot free a lease another instance now holds.</summary>
    [MaxLength(64)]
    public string Owner { get; set; } = string.Empty;

    /// <summary>UTC instant the lease stops protecting the work, after which any instance may take it.</summary>
    public DateTime ExpiresAt { get; set; }
}
