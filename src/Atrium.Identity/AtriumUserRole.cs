using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using QuickSql.Metadata;
using Atrium.Data;

namespace Atrium.Identity;

/// <summary>Membership of a user in a role.</summary>
[Table("AtriumUserRole")]
[Index(nameof(OwnerKey), nameof(UserId), nameof(RoleId), IsUnique = true)]
public sealed class AtriumUserRole : IEntity<long>, ICreationAudited, ITenantEntity
{
    /// <summary>QuickId assigned identifier.</summary>
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    /// <inheritdoc />
    public long? TenantId { get; set; }

    /// <summary>Uniqueness scope of the membership: <c>t:{TenantId}</c> or <c>host</c>.</summary>
    [Required]
    [StringLength(32)]
    public string OwnerKey { get; set; } = string.Empty;

    /// <summary>Subject granted the role.</summary>
    public long UserId { get; set; }

    /// <summary>Role granted to the subject.</summary>
    public long RoleId { get; set; }

    /// <inheritdoc />
    public DateTime CreationTime { get; set; }

    /// <inheritdoc />
    [StringLength(64)]
    public string? CreatorId { get; set; }
}
