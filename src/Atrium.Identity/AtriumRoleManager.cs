using Microsoft.Extensions.Options;
using Atrium.Authorization;
using Atrium.Id;
using Atrium.MultiTenancy;
using Atrium.Results;

namespace Atrium.Identity;

/// <inheritdoc />
public sealed class AtriumRoleManager(
    AtriumIdentityDbContext db,
    IOptions<AtriumIdentityOptions> options,
    IAtriumIdGenerator ids,
    ICurrentTenant currentTenant,
    IAtriumPermissionCacheInvalidator cache) : IAtriumRoleManager
{
    /// <inheritdoc />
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

    /// <summary>Finds a role by name within the ambient tenant.</summary>
    public async ValueTask<AtriumRole?> FindByNameAsync(string name, CancellationToken cancellationToken = default)
        => await FindNormalizedAsync(AtriumIdentityText.Normalize(name), cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<AtriumRole>> ListAsync(CancellationToken cancellationToken = default)
        => await db.Roles.OrderBy(static role => role.NormalizedName).ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    /// <inheritdoc />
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

        // Deleting a role silently revokes everything its members had, and those subjects are exactly the
        // rows this method already loaded, so no tenant-wide sweep is needed.
        foreach (var membership in memberships)
        {
            await InvalidateSubjectAsync(membership.UserId, cancellationToken).ConfigureAwait(false);
        }

        await InvalidateTenantAsync(cancellationToken).ConfigureAwait(false);
        return AtriumResult.Success();
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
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

    /// <inheritdoc />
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

        // The stamp ends existing sessions, but the effective permission set is cached by subject, and a
        // cached set survives a stamp rotation. Without this drop, removing someone from a role leaves
        // every node answering with the old grants until the entry expires.
        await InvalidateSubjectAsync(user.Id, cancellationToken).ConfigureAwait(false);
    }

    // A host without a wired cache still gets an invalidator: the contract owner registers a no-op default
    // in its post phase, so identity writes never depend on the authorization implementation being present.
    ValueTask InvalidateSubjectAsync(long userId, CancellationToken cancellationToken)
        => cache.InvalidateUserAsync(
            userId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            cancellationToken);

    ValueTask InvalidateTenantAsync(CancellationToken cancellationToken)
        => cache.InvalidateTenantAsync(currentTenant.Id, cancellationToken);

    async ValueTask<AtriumRole?> FindNormalizedAsync(string normalized, CancellationToken cancellationToken)
        => string.IsNullOrEmpty(normalized)
            ? null
            : await db.Roles.Where(candidate => candidate.NormalizedName == normalized)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

    static AtriumResult UserNotFound()
        => AtriumResult.Failure(new AtriumError("Identity.UserNotFound", "The account was not found in this scope."));
}
