using Microsoft.Extensions.Options;
using Atrium.Id;
using Atrium.MultiTenancy;
using Atrium.Results;

namespace Atrium.Identity;

/// <summary>
/// Creates and validates framework accounts.
/// </summary>
/// <remarks>
/// Every operation runs inside the ambient tenant, so an account created in a tenant scope belongs to that
/// tenant and a host scope manages host accounts. Failures are returned as <see cref="AtriumResult{T}"/>
/// with stable codes; a failed credential check never says whether the account exists.
/// </remarks>
public interface IAtriumUserManager
{
    /// <summary>Creates an account with a password that satisfies policy.</summary>
    ValueTask<AtriumResult<AtriumUser>> CreateAsync(
        string userName,
        string password,
        string? email = null,
        string? displayName = null,
        CancellationToken cancellationToken = default);

    /// <summary>Finds an account by identifier within the ambient tenant.</summary>
    ValueTask<AtriumUser?> FindByIdAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Finds an account by name within the ambient tenant.</summary>
    ValueTask<AtriumUser?> FindByNameAsync(string userName, CancellationToken cancellationToken = default);

    /// <summary>Lists accounts ordered by name.</summary>
    ValueTask<IReadOnlyList<AtriumUser>> ListAsync(int take, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks a password, applying lockout counting and resetting it on success.
    /// </summary>
    ValueTask<AtriumResult<AtriumUser>> ValidateCredentialsAsync(
        string userName,
        string password,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes a password and rotates the security stamp, which invalidates issued refresh tokens.
    /// </summary>
    ValueTask<AtriumResult> ChangePasswordAsync(
        long userId,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default);

    /// <summary>Sets whether the account may authenticate.</summary>
    ValueTask<AtriumResult> SetEnabledAsync(
        long userId,
        bool isEnabled,
        CancellationToken cancellationToken = default);

    /// <summary>Clears or sets a lockout.</summary>
    ValueTask<AtriumResult> SetLockoutEndAsync(
        long userId,
        DateTime? lockoutEndUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Rotates the security stamp, invalidating tokens that carry the previous value.</summary>
    ValueTask<AtriumResult<string>> RenewSecurityStampAsync(
        long userId,
        CancellationToken cancellationToken = default);

    /// <summary>Logically deletes an account and revokes its role memberships from the read path.</summary>
    ValueTask<AtriumResult> DeleteAsync(long userId, CancellationToken cancellationToken = default);
}

/// <inheritdoc />
public sealed class AtriumUserManager(
    AtriumIdentityDbContext db,
    IOptions<AtriumIdentityOptions> options,
    IAtriumPasswordHasher hasher,
    IAtriumPasswordPolicy policy,
    IAtriumIdGenerator ids,
    ICurrentTenant currentTenant,
    TimeProvider clock) : IAtriumUserManager
{
    public async ValueTask<AtriumResult<AtriumUser>> CreateAsync(
        string userName,
        string password,
        string? email = null,
        string? displayName = null,
        CancellationToken cancellationToken = default)
    {
        var name = RequireName(userName);
        if (name is null)
        {
            return AtriumResult<AtriumUser>.Failure(new AtriumError("Identity.UserNameInvalid", "A user name is required."));
        }

        if (policy.Validate(password) is { } policyFailure)
        {
            return AtriumResult<AtriumUser>.Failure(new AtriumError("Identity.PasswordRejected", policyFailure));
        }

        var normalized = AtriumIdentityText.Normalize(name);
        if (await FindNormalizedAsync(normalized, cancellationToken).ConfigureAwait(false) is not null)
        {
            return AtriumResult<AtriumUser>.Failure(
                new AtriumError("Identity.UserNameAlreadyExists", "That user name is already taken."));
        }

        var user = new AtriumUser
        {
            Id = ids.NextId(),
            OwnerKey = AtriumUser.BuildOwnerKey(currentTenant.Id),
            UserName = name,
            NormalizedUserName = normalized,
            Email = Trim(email),
            DisplayName = Trim(displayName),
            PasswordHash = hasher.Hash(password!),
            SecurityStamp = AtriumIdentityText.RandomToken(options.Value.PasswordSaltSize),
            ConcurrencyStamp = AtriumIdentityText.RandomToken(options.Value.PasswordSaltSize),
            IsEnabled = true,
        };

        db.Users.Add(user);
        var saved = await SaveUniqueAsync(user, normalized, cancellationToken).ConfigureAwait(false);
        return saved ? AtriumResult<AtriumUser>.Success(user) : DuplicateName();
    }

    public async ValueTask<AtriumUser?> FindByIdAsync(long id, CancellationToken cancellationToken = default)
        => await db.Users.Where(user => user.Id == id).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public async ValueTask<AtriumUser?> FindByNameAsync(string userName, CancellationToken cancellationToken = default)
        => await FindNormalizedAsync(AtriumIdentityText.Normalize(RequireName(userName) ?? string.Empty), cancellationToken).ConfigureAwait(false);

    public async ValueTask<IReadOnlyList<AtriumUser>> ListAsync(
        int take,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(take, 1);
        var users = await db.Users
            .OrderBy(static user => user.NormalizedUserName)
            .Take(take)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return users;
    }

    public async ValueTask<AtriumResult<AtriumUser>> ValidateCredentialsAsync(
        string userName,
        string password,
        CancellationToken cancellationToken = default)
    {
        var name = RequireName(userName);
        if (name is null || string.IsNullOrEmpty(password))
        {
            return InvalidCredentials();
        }

        var user = await FindNormalizedAsync(AtriumIdentityText.Normalize(name), cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return InvalidCredentials();
        }

        if (user.IsLockedOut(clock.GetUtcNow().UtcDateTime))
        {
            return AtriumResult<AtriumUser>.Failure(
                new AtriumError("Identity.LockedOut", "This account is temporarily locked."));
        }

        if (!user.IsEnabled)
        {
            return AtriumResult<AtriumUser>.Failure(
                new AtriumError("Identity.Disabled", "This account is disabled."));
        }

        var verified = hasher.Verify(password, user.PasswordHash);
        if (verified == AtriumPasswordVerifyResult.Failure)
        {
            await RecordFailedAccessAsync(user, cancellationToken).ConfigureAwait(false);
            return InvalidCredentials();
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (verified == AtriumPasswordVerifyResult.SuccessNeedsRehash)
        {
            // Raising the configured work factor only protects accounts that sign in again.
            user.PasswordHash = hasher.Hash(password);
        }

        user.AccessFailedCount = 0;
        user.LockoutEnd = null;
        user.LastLoginAt = now;
        user.ConcurrencyStamp = AtriumIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return AtriumResult<AtriumUser>.Success(user);
    }

    public async ValueTask<AtriumResult> ChangePasswordAsync(
        long userId,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        var user = await db.Users.Where(candidate => candidate.Id == userId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return NotFound();
        }

        if (hasher.Verify(currentPassword, user.PasswordHash) == AtriumPasswordVerifyResult.Failure)
        {
            return AtriumResult.Failure(
                new AtriumError("Identity.InvalidCurrentPassword", "The current password is incorrect."));
        }

        if (policy.Validate(newPassword) is { } policyFailure)
        {
            return AtriumResult.Failure(new AtriumError("Identity.PasswordRejected", policyFailure));
        }

        user.PasswordHash = hasher.Hash(newPassword);

        // A password change must end other sessions, and the stamp is what refresh checks against.
        user.SecurityStamp = AtriumIdentityText.RandomToken(options.Value.PasswordSaltSize);
        user.ConcurrencyStamp = AtriumIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return AtriumResult.Success();
    }

    public async ValueTask<AtriumResult> SetEnabledAsync(
        long userId,
        bool isEnabled,
        CancellationToken cancellationToken = default)
    {
        var user = await db.Users.Where(candidate => candidate.Id == userId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return NotFound();
        }

        if (user.IsEnabled == isEnabled)
        {
            return AtriumResult.Success();
        }

        user.IsEnabled = isEnabled;
        if (!isEnabled)
        {
            user.SecurityStamp = AtriumIdentityText.RandomToken(options.Value.PasswordSaltSize);
        }

        user.ConcurrencyStamp = AtriumIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return AtriumResult.Success();
    }

    public async ValueTask<AtriumResult> SetLockoutEndAsync(
        long userId,
        DateTime? lockoutEndUtc,
        CancellationToken cancellationToken = default)
    {
        var user = await db.Users.Where(candidate => candidate.Id == userId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return NotFound();
        }

        user.LockoutEnd = lockoutEndUtc;
        if (lockoutEndUtc is null)
        {
            user.AccessFailedCount = 0;
        }

        user.ConcurrencyStamp = AtriumIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return AtriumResult.Success();
    }

    public async ValueTask<AtriumResult<string>> RenewSecurityStampAsync(
        long userId,
        CancellationToken cancellationToken = default)
    {
        var user = await db.Users.Where(candidate => candidate.Id == userId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return AtriumResult<string>.Failure(
                new AtriumError("Identity.UserNotFound", "The account was not found in this scope."));
        }

        user.SecurityStamp = AtriumIdentityText.RandomToken(options.Value.PasswordSaltSize);
        user.ConcurrencyStamp = AtriumIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return AtriumResult<string>.Success(user.SecurityStamp);
    }

    public async ValueTask<AtriumResult> DeleteAsync(long userId, CancellationToken cancellationToken = default)
    {
        var user = await db.Users.Where(candidate => candidate.Id == userId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return NotFound();
        }

        db.Users.Remove(user);
        user.ConcurrencyStamp = AtriumIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return AtriumResult.Success();
    }

    async Task RecordFailedAccessAsync(AtriumUser user, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        user.AccessFailedCount++;
        if (settings.IsLockoutEnabled && user.AccessFailedCount >= settings.MaxFailedAccessAttempts)
        {
            user.LockoutEnd = clock.GetUtcNow().UtcDateTime.Add(settings.LockoutDuration);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    async ValueTask<AtriumUser?> FindNormalizedAsync(string normalizedUserName, CancellationToken cancellationToken)
        => string.IsNullOrEmpty(normalizedUserName)
            ? null
            : await db.Users.Where(candidate => candidate.NormalizedUserName == normalizedUserName)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

    async ValueTask<bool> SaveUniqueAsync(AtriumUser user, string normalized, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Two concurrent signups can pass the pre-check; the unique index decides, and the loser
            // receives the same friendly failure rather than a database error.
            if (await FindNormalizedAsync(normalized, cancellationToken).ConfigureAwait(false) is null)
            {
                throw;
            }

            return false;
        }
    }

    static AtriumResult<AtriumUser> DuplicateName()
        => AtriumResult<AtriumUser>.Failure(
            new AtriumError("Identity.UserNameAlreadyExists", "That user name is already taken."));

    static AtriumResult<AtriumUser> InvalidCredentials()
        => AtriumResult<AtriumUser>.Failure(
            new AtriumError("Identity.InvalidCredentials", "User name or password is incorrect."));

    static AtriumResult NotFound()
        => AtriumResult.Failure(new AtriumError("Identity.UserNotFound", "The account was not found in this scope."));

    static string? RequireName(string userName)
    {
        if (string.IsNullOrWhiteSpace(userName))
        {
            return null;
        }

        var trimmed = userName.Trim();
        return trimmed.Length > 64 ? null : trimmed;
    }

    static string? Trim(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
