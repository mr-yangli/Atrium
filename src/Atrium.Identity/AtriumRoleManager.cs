using Microsoft.Extensions.Options;
using Atrium.Id;
using Atrium.MultiTenancy;
using Atrium.Results;

namespace Atrium.Identity;

/// <summary>Manages roles and the user-role memberships that carry permissions.</summary>
/// <remarks>
/// The role <see cref="AtriumRole.Name"/> is the key used by permission grants and endpoint policies, so a
/// static role cannot be renamed or deleted, and renaming a normal role is not offered: grants and policies
/// would keep pointing at the old name.
/// </remarks>
public interface IAtriumRoleManager
{
    /// <summary>Creates a role in the ambient tenant.</summary>
    ValueTask<AtriumResult<AtriumRole>> CreateAsync(
        string name,
        bool isStatic = false,
        CancellationToken cancellationToken = default);

    /// <summary>Finds a role by name.</summary>
    ValueTask<AtriumRole?> FindByNameAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Lists roles ordered by name.</summary>
    ValueTask<IReadOnlyList<AtriumRole>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Deletes a role and its memberships.</summary>
    ValueTask<AtriumResult> DeleteAsync(long roleId, CancellationToken cancellationToken = default);

    /// <summary>Adds a user to a role.</summary>
    ValueTask<AtriumResult> AddToRoleAsync(
        long userId,
        string roleName,
        CancellationToken cancellationToken = default);

    /// <summary>Removes a user from a role.</summary>
    ValueTask<AtriumResult> RemoveFromRoleAsync(
        long userId,
        string roleName,
        CancellationToken cancellationToken = default);

    /// <summary>Lists the role names a user holds.</summary>
    ValueTask<IReadOnlyList<string>> GetRoleNamesAsync(long userId, CancellationToken cancellationToken = default);
}

/// <inheritdoc />
public sealed class AtriumRoleManager(
    AtriumIdentityDbContext db,
    IOptions<AtriumIdentityOptions> options,
    IAtriumIdGenerator ids,
    ICurrentTenant currentTenant) : IAtriumRoleManager
{
    public async ValueTask<AtriumResult<AtriumRole>> CreateAsync(
        string name,
        bool isStatic = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 64)
        {
            return AtriumResult<AtriumRole>.Failure(
                new AtriumError("Identity.RoleNameInvalid", "A role name of at most 64 characters is required."));
        }

        var normalized = AtriumIdentityText.Normalize(name);
        if (await FindNormalizedAsync(normalized, cancellationToken).ConfigureAwait(false) is not null)
        {
            return AtriumResult<AtriumRole>.Failure(
                new AtriumError("Identity.RoleAlreadyExists", "That role already exists in this scope."));
        }

        var role = new AtriumRole
        {
            Id = ids.NextId(),
            OwnerKey = AtriumUser.BuildOwnerKey(currentTenant.Id),
            Name = name.Trim(),
            NormalizedName = normalized,
            IsStatic = isStatic,
            ConcurrencyStamp = AtriumIdentityText.RandomToken(options.Value.PasswordSaltSize),
        };

        db.Roles.Add(role);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return AtriumResult<AtriumRole>.Success(role);
    }

    public async ValueTask<AtriumRole?> FindByNameAsync(string name, CancellationToken cancellationToken = default)
        => await FindNormalizedAsync(AtriumIdentityText.Normalize(name), cancellationToken).ConfigureAwait(false);

    public async ValueTask<IReadOnlyList<AtriumRole>> ListAsync(CancellationToken cancellationToken = default)
        => await db.Roles.OrderBy(static role => role.NormalizedName).ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public async ValueTask<AtriumResult> DeleteAsync(long roleId, CancellationToken cancellationToken = default)
    {
        var role = await db.Roles.Where(candidate => candidate.Id == roleId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (role is null)
        {
            return AtriumResult.Failure(new AtriumError("Identity.RoleNotFound", "The role was not found in this scope."));
        }

        if (role.IsStatic)
        {
            return AtriumResult.Failure(
                new AtriumError("Identity.RoleIsStatic", "Static roles are referenced by seed data and policies."));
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
        return AtriumResult.Success();
    }

    public async ValueTask<AtriumResult> AddToRoleAsync(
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

        var role = await FindNormalizedAsync(AtriumIdentityText.Normalize(roleName), cancellationToken)
            .ConfigureAwait(false);
        if (role is null)
        {
            return AtriumResult.Failure(new AtriumError("Identity.RoleNotFound", "The role was not found in this scope."));
        }

        var existing = await db.UserRoles
            .Where(membership => membership.UserId == userId && membership.RoleId == role.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            return AtriumResult.Success();
        }

        db.UserRoles.Add(new AtriumUserRole
        {
            Id = ids.NextId(),
            OwnerKey = AtriumUser.BuildOwnerKey(currentTenant.Id),
            UserId = userId,
            RoleId = role.Id,
        });
        await TouchUserAsync(user, cancellationToken).ConfigureAwait(false);
        return AtriumResult.Success();
    }

    public async ValueTask<AtriumResult> RemoveFromRoleAsync(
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

        var role = await FindNormalizedAsync(AtriumIdentityText.Normalize(roleName), cancellationToken)
            .ConfigureAwait(false);
        if (role is null)
        {
            return AtriumResult.Failure(new AtriumError("Identity.RoleNotFound", "The role was not found in this scope."));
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
        return AtriumResult.Success();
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

    async ValueTask TouchUserAsync(AtriumUser user, CancellationToken cancellationToken)
    {
        // Membership is a permission fact, so the stamp changes and refreshes must see it.
        user.ConcurrencyStamp = AtriumIdentityText.RandomToken(options.Value.PasswordSaltSize);
        user.SecurityStamp = AtriumIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    async ValueTask<AtriumRole?> FindNormalizedAsync(string normalized, CancellationToken cancellationToken)
        => string.IsNullOrEmpty(normalized)
            ? null
            : await db.Roles.Where(candidate => candidate.NormalizedName == normalized)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

    static AtriumResult UserNotFound()
        => AtriumResult.Failure(new AtriumError("Identity.UserNotFound", "The account was not found in this scope."));
}
