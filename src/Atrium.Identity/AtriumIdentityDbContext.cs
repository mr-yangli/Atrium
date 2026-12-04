using QuickSql;
using Atrium.QuickSql;

namespace Atrium.Identity;

/// <summary>Session over the framework identity tables.</summary>
/// <remarks>
/// Derives from <see cref="AtriumDbContext"/> so tenant assignment and the write guard apply to identity
/// rows the same way they do to business rows.
/// </remarks>
public sealed class AtriumIdentityDbContext(QuickSqlOrm orm, IServiceProvider services) : AtriumDbContext(orm, services)
{
    /// <summary>Accounts.</summary>
    public DbSet<AtriumUser> Users => Set<AtriumUser>();

    /// <summary>Roles.</summary>
    public DbSet<AtriumRole> Roles => Set<AtriumRole>();

    /// <summary>Role memberships.</summary>
    public DbSet<AtriumUserRole> UserRoles => Set<AtriumUserRole>();

    /// <summary>Permission decisions stored for roles and users.</summary>
    public DbSet<AtriumPermissionGrantRow> PermissionGrants => Set<AtriumPermissionGrantRow>();

    /// <summary>Refresh tokens, stored as digests only.</summary>
    public DbSet<AtriumRefreshToken> RefreshTokens => Set<AtriumRefreshToken>();

}
