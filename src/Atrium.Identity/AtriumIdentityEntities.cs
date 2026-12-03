using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using QuickSql.Metadata;
using Atrium.Data;

namespace Atrium.Identity;

/// <summary>A framework-owned account, independent of ASP.NET Core Identity.</summary>
[Table("AtriumUser")]
[Index(nameof(OwnerKey), nameof(NormalizedUserName), IsUnique = true)]
public sealed class AtriumUser : IFullAudited, ITenantEntity
{
    /// <summary>QuickId assigned identifier.</summary>
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    /// <inheritdoc />
    public long? TenantId { get; set; }

    /// <summary>Gets or sets the uniqueness scope: <c>t:{TenantId}</c> or <c>host</c>.</summary>
    /// <remarks>
    /// A nullable tenant column cannot carry a portable unique constraint, because SQL treats nulls as
    /// distinct on some engines and duplicate on others. This column is written from
    /// <see cref="TenantId"/> by the user manager so one index works everywhere.
    /// </remarks>
    [Required]
    [StringLength(32)]
    public string OwnerKey { get; set; } = string.Empty;

    [Required]
    [StringLength(64)]
    public string UserName { get; set; } = string.Empty;

    [Required]
    [StringLength(64)]
    public string NormalizedUserName { get; set; } = string.Empty;

    [StringLength(256)]
    public string? Email { get; set; }

    [StringLength(256)]
    public string? DisplayName { get; set; }

    /// <summary>Versioned PBKDF2 digest; never the password.</summary>
    [Required]
    [StringLength(512)]
    public string PasswordHash { get; set; } = string.Empty;

    /// <summary>
    /// Value rotated whenever credentials, membership, or status change. Tokens carry it so a revocation
    /// takes effect on the next refresh instead of waiting for a short-lived access token to expire.
    /// </summary>
    [Required]
    [StringLength(64)]
    public string SecurityStamp { get; set; } = string.Empty;

    /// <summary>Optimistic concurrency token maintained by callers before saving.</summary>
    [Required]
    [StringLength(64)]
    public string ConcurrencyStamp { get; set; } = string.Empty;

    /// <summary>Disabled accounts cannot authenticate even with a correct password.</summary>
    public bool IsEnabled { get; set; } = true;

    public int AccessFailedCount { get; set; }

    /// <summary>UTC time until which failed attempts have locked the account, if any.</summary>
    public DateTime? LockoutEnd { get; set; }

    public DateTime? LastLoginAt { get; set; }

    [StringLength(256)]
    public string? Note { get; set; }

    public DateTime CreationTime { get; set; }

    [StringLength(64)]
    public string? CreatorId { get; set; }

    public DateTime? ModificationTime { get; set; }

    [StringLength(64)]
    public string? ModifierId { get; set; }

    public bool IsDeleted { get; set; }

    public DateTime? DeletedAt { get; set; }

    /// <summary>Gets whether a lockout is currently in effect at the given UTC instant.</summary>
    public bool IsLockedOut(DateTime utcNow) => LockoutEnd is { } end && end > utcNow;

    /// <summary>Gets the uniqueness scope for a tenant identifier.</summary>
    public static string BuildOwnerKey(long? tenantId) => tenantId is { } id ? $"t:{id}" : "host";
}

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

/// <summary>
/// One issued refresh token. Only the digest is stored, so a database read cannot replay a live token.
/// </summary>
[Table("AtriumRefreshToken")]
[Index(nameof(TokenHash), IsUnique = true)]
[Index(nameof(OwnerKey), nameof(UserId))]
[Index(nameof(FamilyId))]
public sealed class AtriumRefreshToken : ITenantEntity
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

    /// <summary>Base64url SHA-256 of the value handed to the client.</summary>
    [Required]
    [StringLength(64)]
    public string TokenHash { get; set; } = string.Empty;

    /// <summary>
    /// Rotation lineage. Every redeemed token records its predecessor's family, so presenting an old token
    /// from the same family proves reuse and revokes the whole line.
    /// </summary>
    [Required]
    [StringLength(64)]
    public string FamilyId { get; set; } = string.Empty;

    /// <summary>Security stamp of the user when issued; a changed stamp invalidates the token.</summary>
    [Required]
    [StringLength(64)]
    public string SecurityStamp { get; set; } = string.Empty;

    public DateTime IssuedAt { get; set; }

    public DateTime ExpiresAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    /// <summary>Reason recorded on revocation, for audit rather than client display.</summary>
    [StringLength(64)]
    public string? RevokedReason { get; set; }

    /// <summary>Digest of the token that replaced this one during rotation.</summary>
    [StringLength(64)]
    public string? ReplacedByHash { get; set; }

    /// <summary>Gets whether the token can still be redeemed at the given UTC instant.</summary>
    public bool IsUsable(DateTime utcNow) => RevokedAt is null && ExpiresAt > utcNow;
}
