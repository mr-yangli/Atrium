using QuickSql;
using Motte.QuickSql;

namespace Motte.Identity;

/// <summary>Session over the framework identity tables.</summary>
/// <remarks>
/// Derives from <see cref="MotteDbContext"/> so tenant assignment and the write guard apply to identity
/// rows the same way they do to business rows.
/// </remarks>
public sealed class MotteIdentityDbContext(QuickSqlOrm orm, IServiceProvider services) : MotteDbContext(orm, services)
{
    /// <summary>Accounts.</summary>
    public DbSet<MotteUser> Users => Set<MotteUser>();

    /// <summary>Roles.</summary>
    public DbSet<MotteRole> Roles => Set<MotteRole>();

    /// <summary>Role memberships.</summary>
    public DbSet<MotteUserRole> UserRoles => Set<MotteUserRole>();

    /// <summary>Permission decisions stored for roles and users.</summary>
    public DbSet<MottePermissionGrantRow> PermissionGrants => Set<MottePermissionGrantRow>();

    /// <summary>Refresh tokens, stored as digests only.</summary>
    public DbSet<MotteRefreshToken> RefreshTokens => Set<MotteRefreshToken>();

}
