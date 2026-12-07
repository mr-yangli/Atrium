using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using QuickSql.Metadata;
using Motte.Data;

namespace Motte.Identity;

/// <summary>Stored permission decision for a role or a user.</summary>
// The table is named shorter than the type on purpose. QuickSql derives an index name as
// IX_<table>_<members>, and this entity's unique index spans four columns: with the type's own name that
// comes to 72 characters, and MySQL caps identifiers at 64 — structure sync then fails while creating the
// index, which is to say Motte.Identity could not be installed on MySQL at all (measured on a live target
// on 2026-12-07). MotteGrant keeps the generated name at 62; MotteSchemaNamingTests fails the gate if a
// future composite index overflows again. Upstream QuickSql gained a cap for exactly this (IndexNaming folds
// an over-long name down with a hash suffix), but the published 11.0.0 assemblies do not contain it — so this
// name stays short until a release that carries the cap ships, or every consumer returns to the rejection.
[Table("MotteGrant")]
[Index(nameof(OwnerKey), nameof(ProviderName), nameof(ResourceId), nameof(PermissionName), IsUnique = true)]
public sealed class MottePermissionGrantRow : IEntity<long>, ICreationAudited, ITenantEntity
{
    /// <summary>QuickId assigned identifier.</summary>
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    /// <inheritdoc />
    public long? TenantId { get; set; }

    /// <summary>Uniqueness scope: <c>t:{TenantId}</c> or <c>host</c>.</summary>
    [Required]
    [StringLength(32)]
    public string OwnerKey { get; set; } = string.Empty;

    /// <summary>Provider the grant belongs to, matching <c>IPermissionValueProvider.Name</c>.</summary>
    [Required]
    [StringLength(16)]
    public string ProviderName { get; set; } = string.Empty;

    /// <summary>Role name or user identifier the grant applies to.</summary>
    [Required]
    [StringLength(64)]
    public string ResourceId { get; set; } = string.Empty;

    /// <summary>Declared permission this row decides, or a prefix when the grant covers a subtree.</summary>
    [Required]
    [StringLength(128)]
    public string PermissionName { get; set; } = string.Empty;

    /// <summary>A false value is an explicit denial that outranks grants from other providers.</summary>
    public bool IsGranted { get; set; } = true;

    /// <inheritdoc />
    public DateTime CreationTime { get; set; }

    /// <inheritdoc />
    [StringLength(64)]
    public string? CreatorId { get; set; }
}
