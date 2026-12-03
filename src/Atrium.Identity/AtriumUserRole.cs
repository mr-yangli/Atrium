using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using QuickSql.Metadata;
using Atrium.Data;

namespace Atrium.Identity;

/// <summary>Membership of a user in a role.</summary>
[Table("AtriumUserRole")]
[Index(nameof(OwnerKey), nameof(UserId), nameof(RoleId), IsUnique = true)]
public sealed class AtriumUserRole : ICreationAudited, ITenantEntity
{
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    /// <inheritdoc />
    public long? TenantId { get; set; }

    [Required]
    [StringLength(32)]
    public string OwnerKey { get; set; } = string.Empty;

    public long UserId { get; set; }

    public long RoleId { get; set; }

    public DateTime CreationTime { get; set; }

    [StringLength(64)]
    public string? CreatorId { get; set; }
}
