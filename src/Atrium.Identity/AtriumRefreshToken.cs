using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using QuickSql.Metadata;
using Atrium.Data;

namespace Atrium.Identity;

/// <summary>
/// One issued refresh token. Only the digest is stored, so a database read cannot replay a live token.
/// </summary>
[Table("AtriumRefreshToken")]
[Index(nameof(TokenHash), IsUnique = true)]
[Index(nameof(OwnerKey), nameof(UserId))]
[Index(nameof(FamilyId))]
[Index(nameof(ExpiresAt))]
public sealed class AtriumRefreshToken : IEntity<long>, ITenantEntity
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

    /// <summary>Subject the token was issued to.</summary>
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

    /// <summary>UTC instant the token was minted.</summary>
    public DateTime IssuedAt { get; set; }

    /// <summary>UTC instant after which the token can no longer be redeemed.</summary>
    public DateTime ExpiresAt { get; set; }

    /// <summary>UTC instant of revocation, rotation, or reuse detection. Never cleared: a revoked row is the evidence that a chain was terminated.</summary>
    public DateTime? RevokedAt { get; set; }

    /// <summary>Reason recorded on revocation, for audit rather than client display.</summary>
    [StringLength(64)]
    public string? RevokedReason { get; set; }

    /// <summary>Digest of the token that replaced this one during rotation.</summary>
    [StringLength(64)]
    public string? ReplacedByHash { get; set; }

    /// <summary>
    /// Rotation guard. QuickSql treats a member with this name as a concurrency token, so a redeem that
    /// loaded an un-revoked row cannot quietly overwrite one that another redeem already rotated: the losing
    /// save fails, and rotation stays single-use across processes.
    /// </summary>
    [Required]
    [StringLength(64)]
    public string ConcurrencyStamp { get; set; } = string.Empty;

    /// <summary>Gets whether the token can still be redeemed at the given UTC instant.</summary>
    public bool IsUsable(DateTime utcNow) => RevokedAt is null && ExpiresAt > utcNow;
}
