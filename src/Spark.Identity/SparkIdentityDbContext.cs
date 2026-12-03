using QuickSql;
using Spark.QuickSql;

namespace Spark.Identity;

/// <summary>Session over the framework identity tables.</summary>
/// <remarks>
/// Derives from <see cref="SparkDbContext"/> so tenant assignment and the write guard apply to identity
/// rows the same way they do to business rows.
/// </remarks>
public sealed class SparkIdentityDbContext(QuickSqlOrm orm, IServiceProvider services) : SparkDbContext(orm, services)
{
    /// <summary>Accounts.</summary>
    public DbSet<SparkUser> Users => Set<SparkUser>();

    /// <summary>Roles.</summary>
    public DbSet<SparkRole> Roles => Set<SparkRole>();

    /// <summary>Role memberships.</summary>
    public DbSet<SparkUserRole> UserRoles => Set<SparkUserRole>();

    /// <summary>Permission decisions stored for roles and users.</summary>
    public DbSet<SparkPermissionGrantRow> PermissionGrants => Set<SparkPermissionGrantRow>();

    /// <summary>Refresh tokens, stored as digests only.</summary>
    public DbSet<SparkRefreshToken> RefreshTokens => Set<SparkRefreshToken>();
}
