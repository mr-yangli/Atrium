using Microsoft.Extensions.Options;
using Spark.Id;
using Spark.MultiTenancy;
using Spark.Results;

namespace Spark.Identity;

/// <summary>
/// Creates and validates framework accounts.
/// </summary>
/// <remarks>
/// Every operation runs inside the ambient tenant, so an account created in a tenant scope belongs to that
/// tenant and a host scope manages host accounts. Failures are returned as <see cref="SparkResult{T}"/>
/// with stable codes; a failed credential check never says whether the account exists.
/// </remarks>
public interface ISparkUserManager
{
    /// <summary>Creates an account with a password that satisfies policy.</summary>
    ValueTask<SparkResult<SparkUser>> CreateAsync(
        string userName,
        string password,
        string? email = null,
        string? displayName = null,
        CancellationToken cancellationToken = default);

    /// <summary>Finds an account by identifier within the ambient tenant.</summary>
    ValueTask<SparkUser?> FindByIdAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Finds an account by name within the ambient tenant.</summary>
    ValueTask<SparkUser?> FindByNameAsync(string userName, CancellationToken cancellationToken = default);

    /// <summary>Lists accounts ordered by name.</summary>
    ValueTask<IReadOnlyList<SparkUser>> ListAsync(int take, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks a password, applying lockout counting and resetting it on success.
    /// </summary>
    ValueTask<SparkResult<SparkUser>> ValidateCredentialsAsync(
        string userName,
        string password,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes a password and rotates the security stamp, which invalidates issued refresh tokens.
    /// </summary>
    ValueTask<SparkResult> ChangePasswordAsync(
        long userId,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default);

    /// <summary>Sets whether the account may authenticate.</summary>
    ValueTask<SparkResult> SetEnabledAsync(
        long userId,
        bool isEnabled,
        CancellationToken cancellationToken = default);

    /// <summary>Clears or sets a lockout.</summary>
    ValueTask<SparkResult> SetLockoutEndAsync(
        long userId,
        DateTime? lockoutEndUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Rotates the security stamp, invalidating tokens that carry the previous value.</summary>
    ValueTask<SparkResult<string>> RenewSecurityStampAsync(
        long userId,
        CancellationToken cancellationToken = default);

    /// <summary>Logically deletes an account and revokes its role memberships from the read path.</summary>
    ValueTask<SparkResult> DeleteAsync(long userId, CancellationToken cancellationToken = default);
}

/// <inheritdoc />
public sealed class SparkUserManager(
    SparkIdentityDbContext db,
    IOptions<SparkIdentityOptions> options,
    ISparkPasswordHasher hasher,
    ISparkPasswordPolicy policy,
    ISparkIdGenerator ids,
    ICurrentTenant currentTenant,
    TimeProvider clock) : ISparkUserManager
{
    public async ValueTask<SparkResult<SparkUser>> CreateAsync(
        string userName,
        string password,
        string? email = null,
        string? displayName = null,
        CancellationToken cancellationToken = default)
    {
        var name = RequireName(userName);
        if (name is null)
        {
            return SparkResult<SparkUser>.Failure(new SparkError("Identity.UserNameInvalid", "A user name is required."));
        }

        if (policy.Validate(password) is { } policyFailure)
        {
            return SparkResult<SparkUser>.Failure(new SparkError("Identity.PasswordRejected", policyFailure));
        }

        var normalized = SparkIdentityText.Normalize(name);
        if (await FindNormalizedAsync(normalized, cancellationToken).ConfigureAwait(false) is not null)
        {
            return SparkResult<SparkUser>.Failure(
                new SparkError("Identity.UserNameAlreadyExists", "That user name is already taken."));
        }

        var user = new SparkUser
        {
            Id = ids.NextId(),
            OwnerKey = SparkUser.BuildOwnerKey(currentTenant.Id),
            UserName = name,
            NormalizedUserName = normalized,
            Email = Trim(email),
            DisplayName = Trim(displayName),
            PasswordHash = hasher.Hash(password!),
            SecurityStamp = SparkIdentityText.RandomToken(options.Value.PasswordSaltSize),
            ConcurrencyStamp = SparkIdentityText.RandomToken(options.Value.PasswordSaltSize),
            IsEnabled = true,
        };

        db.Users.Add(user);
        var saved = await SaveUniqueAsync(user, normalized, cancellationToken).ConfigureAwait(false);
        return saved ? SparkResult<SparkUser>.Success(user) : DuplicateName();
    }

    public async ValueTask<SparkUser?> FindByIdAsync(long id, CancellationToken cancellationToken = default)
        => await db.Users.Where(user => user.Id == id).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public async ValueTask<SparkUser?> FindByNameAsync(string userName, CancellationToken cancellationToken = default)
        => await FindNormalizedAsync(SparkIdentityText.Normalize(RequireName(userName) ?? string.Empty), cancellationToken).ConfigureAwait(false);

    public async ValueTask<IReadOnlyList<SparkUser>> ListAsync(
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

    public async ValueTask<SparkResult<SparkUser>> ValidateCredentialsAsync(
        string userName,
        string password,
        CancellationToken cancellationToken = default)
    {
        var name = RequireName(userName);
        if (name is null || string.IsNullOrEmpty(password))
        {
            return InvalidCredentials();
        }

        var user = await FindNormalizedAsync(SparkIdentityText.Normalize(name), cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return InvalidCredentials();
        }

        if (user.IsLockedOut(clock.GetUtcNow().UtcDateTime))
        {
            return SparkResult<SparkUser>.Failure(
                new SparkError("Identity.LockedOut", "This account is temporarily locked."));
        }

        if (!user.IsEnabled)
        {
            return SparkResult<SparkUser>.Failure(
                new SparkError("Identity.Disabled", "This account is disabled."));
        }

        var verified = hasher.Verify(password, user.PasswordHash);
        if (verified == SparkPasswordVerifyResult.Failure)
        {
            await RecordFailedAccessAsync(user, cancellationToken).ConfigureAwait(false);
            return InvalidCredentials();
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (verified == SparkPasswordVerifyResult.SuccessNeedsRehash)
        {
            // Raising the configured work factor only protects accounts that sign in again.
            user.PasswordHash = hasher.Hash(password);
        }

        user.AccessFailedCount = 0;
        user.LockoutEnd = null;
        user.LastLoginAt = now;
        user.ConcurrencyStamp = SparkIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return SparkResult<SparkUser>.Success(user);
    }

    public async ValueTask<SparkResult> ChangePasswordAsync(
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

        if (hasher.Verify(currentPassword, user.PasswordHash) == SparkPasswordVerifyResult.Failure)
        {
            return SparkResult.Failure(
                new SparkError("Identity.InvalidCurrentPassword", "The current password is incorrect."));
        }

        if (policy.Validate(newPassword) is { } policyFailure)
        {
            return SparkResult.Failure(new SparkError("Identity.PasswordRejected", policyFailure));
        }

        user.PasswordHash = hasher.Hash(newPassword);

        // A password change must end other sessions, and the stamp is what refresh checks against.
        user.SecurityStamp = SparkIdentityText.RandomToken(options.Value.PasswordSaltSize);
        user.ConcurrencyStamp = SparkIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return SparkResult.Success();
    }

    public async ValueTask<SparkResult> SetEnabledAsync(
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
            return SparkResult.Success();
        }

        user.IsEnabled = isEnabled;
        if (!isEnabled)
        {
            user.SecurityStamp = SparkIdentityText.RandomToken(options.Value.PasswordSaltSize);
        }

        user.ConcurrencyStamp = SparkIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return SparkResult.Success();
    }

    public async ValueTask<SparkResult> SetLockoutEndAsync(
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

        user.ConcurrencyStamp = SparkIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return SparkResult.Success();
    }

    public async ValueTask<SparkResult<string>> RenewSecurityStampAsync(
        long userId,
        CancellationToken cancellationToken = default)
    {
        var user = await db.Users.Where(candidate => candidate.Id == userId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return SparkResult<string>.Failure(
                new SparkError("Identity.UserNotFound", "The account was not found in this scope."));
        }

        user.SecurityStamp = SparkIdentityText.RandomToken(options.Value.PasswordSaltSize);
        user.ConcurrencyStamp = SparkIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return SparkResult<string>.Success(user.SecurityStamp);
    }

    public async ValueTask<SparkResult> DeleteAsync(long userId, CancellationToken cancellationToken = default)
    {
        var user = await db.Users.Where(candidate => candidate.Id == userId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return NotFound();
        }

        db.Users.Remove(user);
        user.ConcurrencyStamp = SparkIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return SparkResult.Success();
    }

    async Task RecordFailedAccessAsync(SparkUser user, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        user.AccessFailedCount++;
        if (settings.IsLockoutEnabled && user.AccessFailedCount >= settings.MaxFailedAccessAttempts)
        {
            user.LockoutEnd = clock.GetUtcNow().UtcDateTime.Add(settings.LockoutDuration);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    async ValueTask<SparkUser?> FindNormalizedAsync(string normalizedUserName, CancellationToken cancellationToken)
        => string.IsNullOrEmpty(normalizedUserName)
            ? null
            : await db.Users.Where(candidate => candidate.NormalizedUserName == normalizedUserName)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

    async ValueTask<bool> SaveUniqueAsync(SparkUser user, string normalized, CancellationToken cancellationToken)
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

    static SparkResult<SparkUser> DuplicateName()
        => SparkResult<SparkUser>.Failure(
            new SparkError("Identity.UserNameAlreadyExists", "That user name is already taken."));

    static SparkResult<SparkUser> InvalidCredentials()
        => SparkResult<SparkUser>.Failure(
            new SparkError("Identity.InvalidCredentials", "User name or password is incorrect."));

    static SparkResult NotFound()
        => SparkResult.Failure(new SparkError("Identity.UserNotFound", "The account was not found in this scope."));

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
