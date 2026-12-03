using Microsoft.Extensions.Options;
using Spark.Id;
using Spark.MultiTenancy;
using Spark.Results;

namespace Spark.Identity;

/// <summary>Manages roles and the user-role memberships that carry permissions.</summary>
/// <remarks>
/// The role <see cref="SparkRole.Name"/> is the key used by permission grants and endpoint policies, so a
/// static role cannot be renamed or deleted, and renaming a normal role is not offered: grants and policies
/// would keep pointing at the old name.
/// </remarks>
public interface ISparkRoleManager
{
    /// <summary>Creates a role in the ambient tenant.</summary>
    ValueTask<SparkResult<SparkRole>> CreateAsync(
        string name,
        bool isStatic = false,
        CancellationToken cancellationToken = default);

    /// <summary>Finds a role by name.</summary>
    ValueTask<SparkRole?> FindByNameAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Lists roles ordered by name.</summary>
    ValueTask<IReadOnlyList<SparkRole>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Deletes a role and its memberships.</summary>
    ValueTask<SparkResult> DeleteAsync(long roleId, CancellationToken cancellationToken = default);

    /// <summary>Adds a user to a role.</summary>
    ValueTask<SparkResult> AddToRoleAsync(
        long userId,
        string roleName,
        CancellationToken cancellationToken = default);

    /// <summary>Removes a user from a role.</summary>
    ValueTask<SparkResult> RemoveFromRoleAsync(
        long userId,
        string roleName,
        CancellationToken cancellationToken = default);

    /// <summary>Lists the role names a user holds.</summary>
    ValueTask<IReadOnlyList<string>> GetRoleNamesAsync(long userId, CancellationToken cancellationToken = default);
}

/// <inheritdoc />
public sealed class SparkRoleManager(
    SparkIdentityDbContext db,
    IOptions<SparkIdentityOptions> options,
    ISparkIdGenerator ids,
    ICurrentTenant currentTenant) : ISparkRoleManager
{
    public async ValueTask<SparkResult<SparkRole>> CreateAsync(
        string name,
        bool isStatic = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 64)
        {
            return SparkResult<SparkRole>.Failure(
                new SparkError("Identity.RoleNameInvalid", "A role name of at most 64 characters is required."));
        }

        var normalized = SparkIdentityText.Normalize(name);
        if (await FindNormalizedAsync(normalized, cancellationToken).ConfigureAwait(false) is not null)
        {
            return SparkResult<SparkRole>.Failure(
                new SparkError("Identity.RoleAlreadyExists", "That role already exists in this scope."));
        }

        var role = new SparkRole
        {
            Id = ids.NextId(),
            OwnerKey = SparkUser.BuildOwnerKey(currentTenant.Id),
            Name = name.Trim(),
            NormalizedName = normalized,
            IsStatic = isStatic,
            ConcurrencyStamp = SparkIdentityText.RandomToken(options.Value.PasswordSaltSize),
        };

        db.Roles.Add(role);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return SparkResult<SparkRole>.Success(role);
    }

    public async ValueTask<SparkRole?> FindByNameAsync(string name, CancellationToken cancellationToken = default)
        => await FindNormalizedAsync(SparkIdentityText.Normalize(name), cancellationToken).ConfigureAwait(false);

    public async ValueTask<IReadOnlyList<SparkRole>> ListAsync(CancellationToken cancellationToken = default)
        => await db.Roles.OrderBy(static role => role.NormalizedName).ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public async ValueTask<SparkResult> DeleteAsync(long roleId, CancellationToken cancellationToken = default)
    {
        var role = await db.Roles.Where(candidate => candidate.Id == roleId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (role is null)
        {
            return SparkResult.Failure(new SparkError("Identity.RoleNotFound", "The role was not found in this scope."));
        }

        if (role.IsStatic)
        {
            return SparkResult.Failure(
                new SparkError("Identity.RoleIsStatic", "Static roles are referenced by seed data and policies."));
        }

        var memberships = await db.UserRoles
            .Where(membership => membership.RoleId == roleId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var membership in memberships)
        {
            db.UserRoles.Remove(membership);
        }

        db.Roles.Remove(role);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return SparkResult.Success();
    }

    public async ValueTask<SparkResult> AddToRoleAsync(
        long userId,
        string roleName,
        CancellationToken cancellationToken = default)
    {
        var user = await db.Users.Where(candidate => candidate.Id == userId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return UserNotFound();
        }

        var role = await FindNormalizedAsync(SparkIdentityText.Normalize(roleName), cancellationToken)
            .ConfigureAwait(false);
        if (role is null)
        {
            return SparkResult.Failure(new SparkError("Identity.RoleNotFound", "The role was not found in this scope."));
        }

        var existing = await db.UserRoles
            .Where(membership => membership.UserId == userId && membership.RoleId == role.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            return SparkResult.Success();
        }

        db.UserRoles.Add(new SparkUserRole
        {
            Id = ids.NextId(),
            OwnerKey = SparkUser.BuildOwnerKey(currentTenant.Id),
            UserId = userId,
            RoleId = role.Id,
        });
        await TouchUserAsync(user, cancellationToken).ConfigureAwait(false);
        return SparkResult.Success();
    }

    public async ValueTask<SparkResult> RemoveFromRoleAsync(
        long userId,
        string roleName,
        CancellationToken cancellationToken = default)
    {
        var user = await db.Users.Where(candidate => candidate.Id == userId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return UserNotFound();
        }

        var role = await FindNormalizedAsync(SparkIdentityText.Normalize(roleName), cancellationToken)
            .ConfigureAwait(false);
        if (role is null)
        {
            return SparkResult.Failure(new SparkError("Identity.RoleNotFound", "The role was not found in this scope."));
        }

        var memberships = await db.UserRoles
            .Where(membership => membership.UserId == userId && membership.RoleId == role.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var membership in memberships)
        {
            db.UserRoles.Remove(membership);
        }

        await TouchUserAsync(user, cancellationToken).ConfigureAwait(false);
        return SparkResult.Success();
    }

    public async ValueTask<IReadOnlyList<string>> GetRoleNamesAsync(
        long userId,
        CancellationToken cancellationToken = default)
    {
        var memberships = await db.UserRoles
            .Where(membership => membership.UserId == userId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (memberships.Count == 0)
        {
            return [];
        }

        var roleIds = memberships.Select(static membership => membership.RoleId).ToArray();
        var roles = await db.Roles
            .Where(role => roleIds.Contains(role.Id))
            .OrderBy(static role => role.NormalizedName)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return roles.Select(static role => role.Name).ToArray();
    }

    async ValueTask TouchUserAsync(SparkUser user, CancellationToken cancellationToken)
    {
        // Membership is a permission fact, so the stamp changes and refreshes must see it.
        user.ConcurrencyStamp = SparkIdentityText.RandomToken(options.Value.PasswordSaltSize);
        user.SecurityStamp = SparkIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    async ValueTask<SparkRole?> FindNormalizedAsync(string normalized, CancellationToken cancellationToken)
        => string.IsNullOrEmpty(normalized)
            ? null
            : await db.Roles.Where(candidate => candidate.NormalizedName == normalized)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

    static SparkResult UserNotFound()
        => SparkResult.Failure(new SparkError("Identity.UserNotFound", "The account was not found in this scope."));
}
