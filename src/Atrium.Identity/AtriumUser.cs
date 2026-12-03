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
