using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using QuickSql.Metadata;
using Atrium.Data;

namespace Atrium.Identity;

/// <summary>A named group of permissions, scoped to the host or to one tenant.</summary>
[Table("AtriumRole")]
[Index(nameof(OwnerKey), nameof(NormalizedName), IsUnique = true)]
public sealed class AtriumRole : IFullAudited, ITenantEntity
{
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    /// <inheritdoc />
    public long? TenantId { get; set; }

    [Required]
    [StringLength(32)]
    public string OwnerKey { get; set; } = string.Empty;

    [Required]
    [StringLength(64)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [StringLength(64)]
    public string NormalizedName { get; set; } = string.Empty;

    /// <summary>Static roles cannot be renamed or deleted, because seed data and policies name them.</summary>
    public bool IsStatic { get; set; }

    [Required]
    [StringLength(64)]
    public string ConcurrencyStamp { get; set; } = string.Empty;

    public DateTime CreationTime { get; set; }

    [StringLength(64)]
    public string? CreatorId { get; set; }

    public DateTime? ModificationTime { get; set; }

    [StringLength(64)]
    public string? ModifierId { get; set; }

    public bool IsDeleted { get; set; }

    public DateTime? DeletedAt { get; set; }
}
