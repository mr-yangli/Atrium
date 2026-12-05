using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using QuickSql.Metadata;
using Atrium.Data;

namespace Atrium.Identity;

/// <summary>A named group of permissions, scoped to the host or to one tenant.</summary>
[Table("AtriumRole")]
[Index(nameof(OwnerKey), nameof(NormalizedName), IsUnique = true)]
public sealed class AtriumRole : IEntity<long>, IFullAudited, ITenantEntity
{
    /// <summary>QuickId assigned identifier.</summary>
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    /// <inheritdoc />
    public long? TenantId { get; set; }

    /// <summary>Uniqueness scope: <c>t:{TenantId}</c> or <c>host</c>. A nullable column cannot carry a portable unique constraint, so role names are scoped by this value instead.</summary>
    [Required]
    [StringLength(32)]
    public string OwnerKey { get; set; } = string.Empty;

    /// <summary>Role name as displayed and referenced by grants.</summary>
    [Required]
    [StringLength(64)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Uppercased form used for lookups and the unique index.</summary>
    [Required]
    [StringLength(64)]
    public string NormalizedName { get; set; } = string.Empty;

    /// <summary>Static roles cannot be renamed or deleted, because seed data and policies name them.</summary>
    public bool IsStatic { get; set; }

    /// <summary>Optimistic concurrency token maintained by callers before saving.</summary>
    [Required]
    [StringLength(64)]
    public string ConcurrencyStamp { get; set; } = string.Empty;

    /// <inheritdoc />
    public DateTime CreationTime { get; set; }

    /// <inheritdoc />
    [StringLength(64)]
    public string? CreatorId { get; set; }

    /// <inheritdoc />
    public DateTime? ModificationTime { get; set; }

    /// <inheritdoc />
    [StringLength(64)]
    public string? ModifierId { get; set; }

    /// <inheritdoc />
    public bool IsDeleted { get; set; }

    /// <inheritdoc />
    public DateTime? DeletedAt { get; set; }
}
