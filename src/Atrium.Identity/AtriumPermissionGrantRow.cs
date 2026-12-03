using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using QuickSql.Metadata;
using Atrium.Data;

namespace Atrium.Identity;

/// <summary>Stored permission decision for a role or a user.</summary>
[Table("AtriumPermissionGrant")]
[Index(nameof(OwnerKey), nameof(ProviderName), nameof(ResourceId), nameof(PermissionName), IsUnique = true)]
public sealed class AtriumPermissionGrantRow : ICreationAudited, ITenantEntity
{
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    /// <inheritdoc />
    public long? TenantId { get; set; }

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

    [Required]
    [StringLength(128)]
    public string PermissionName { get; set; } = string.Empty;

    /// <summary>A false value is an explicit denial that outranks grants from other providers.</summary>
    public bool IsGranted { get; set; } = true;

    public DateTime CreationTime { get; set; }

    [StringLength(64)]
    public string? CreatorId { get; set; }
}
