using Microsoft.Extensions.Options;
using Motte.Authorization;
using Motte.Id;
using Motte.MultiTenancy;
using Motte.Results;

namespace Motte.Identity;

/// <inheritdoc />
public sealed class MotteUserManager(
    MotteIdentityDbContext db,
    IOptions<MotteIdentityOptions> options,
    IMottePasswordHasher hasher,
    IMottePasswordPolicy policy,
    IMotteIdGenerator ids,
    ICurrentTenant currentTenant,
    TimeProvider clock,
    IMottePermissionCacheInvalidator cache) : IMotteUserManager
{
    /// <inheritdoc />
    public async ValueTask<MotteResult<MotteUser>> CreateAsync(
        string userName,
        string password,
        string? email = null,
        string? displayName = null,
        CancellationToken cancellationToken = default)
    {
        var name = RequireName(userName);
        if (name is null)
        {
            return MotteResult<MotteUser>.Failure(new MotteError("Identity.UserNameInvalid", "A user name is required."));
        }

        if (policy.Validate(password) is { } policyFailure)
        {
            return MotteResult<MotteUser>.Failure(new MotteError("Identity.PasswordRejected", policyFailure));
        }

        var normalized = MotteIdentityText.Normalize(name);
        if (await FindNormalizedAsync(normalized, cancellationToken).ConfigureAwait(false) is not null)
        {
            return MotteResult<MotteUser>.Failure(
                new MotteError("Identity.UserNameAlreadyExists", "That user name is already taken."));
        }

        var user = new MotteUser
        {
            Id = ids.NextId(),
            OwnerKey = MotteUser.BuildOwnerKey(currentTenant.Id),
            UserName = name,
            NormalizedUserName = normalized,
            Email = Trim(email),
            DisplayName = Trim(displayName),
            PasswordHash = hasher.Hash(password!),
            SecurityStamp = MotteIdentityText.RandomToken(options.Value.PasswordSaltSize),
            ConcurrencyStamp = MotteIdentityText.RandomToken(options.Value.PasswordSaltSize),
            IsEnabled = true,
        };

        db.Users.Add(user);
        var saved = await SaveUniqueAsync(user, normalized, cancellationToken).ConfigureAwait(false);
        return saved ? MotteResult<MotteUser>.Success(user) : DuplicateName();
    }

    /// <inheritdoc />
    public async ValueTask<MotteUser?> FindByIdAsync(long id, CancellationToken cancellationToken = default)
        => await db.Users.Where(user => user.Id == id).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<MotteUser?> FindByNameAsync(string userName, CancellationToken cancellationToken = default)
        => await FindNormalizedAsync(MotteIdentityText.Normalize(RequireName(userName) ?? string.Empty), cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<MotteUser>> ListAsync(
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

    /// <inheritdoc />
    public async ValueTask<MotteResult<MotteUser>> ValidateCredentialsAsync(
        string userName,
        string password,
        CancellationToken cancellationToken = default)
    {
        var name = RequireName(userName);
        if (name is null || string.IsNullOrEmpty(password))
        {
            return InvalidCredentials();
        }

        var user = await FindNormalizedAsync(MotteIdentityText.Normalize(name), cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            // Burn the same work a real verification would, otherwise a missing account answers in
            // milliseconds and the endpoint becomes an account enumerator. The result is discarded: the
            // caller gets the same error code either way.
            _ = hasher.Verify(password, hasher.DummyHash);
            return InvalidCredentials();
        }

        // The password is checked first, on every existing account, for two reasons. A branch that answers
        // "locked" or "disabled" before verifying is an account enumerator (a wrong guess plus a distinct
        // status proves the name exists), and a branch that returns without hashing answers in milliseconds
        // while an ordinary guess costs the full work factor, which enumerates by timing as well. The
        // account's own state is therefore reported only to a caller who produced the right password —
        // which is exactly the caller that needs to hear it.
        var verified = hasher.Verify(password, user.PasswordHash);
        var isLockedOut = user.IsLockedOut(clock.GetUtcNow().UtcDateTime);
        if (verified == MottePasswordVerifyResult.Failure)
        {
            // A locked account stops accumulating failures. Counting them would let the same guesses that
            // are refused keep pushing the lockout forward, turning a bounded penalty into a permanent one.
            if (!isLockedOut)
            {
                await RecordFailedAccessAsync(user, cancellationToken).ConfigureAwait(false);
            }

            return InvalidCredentials();
        }

        if (isLockedOut)
        {
            return MotteResult<MotteUser>.Failure(
                new MotteError("Identity.LockedOut", "This account is temporarily locked."));
        }

        if (!user.IsEnabled)
        {
            return MotteResult<MotteUser>.Failure(
                new MotteError("Identity.Disabled", "This account is disabled."));
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (verified == MottePasswordVerifyResult.SuccessNeedsRehash)
        {
            // Raising the configured work factor only protects accounts that sign in again.
            user.PasswordHash = hasher.Hash(password);
        }

        user.AccessFailedCount = 0;
        user.LockoutEnd = null;
        user.LastLoginAt = now;
        user.ConcurrencyStamp = MotteIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MotteResult<MotteUser>.Success(user);
    }

    /// <inheritdoc />
    public async ValueTask<MotteResult> ChangePasswordAsync(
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

        // This endpoint verifies a password, so it is a guessing surface just like sign-in, and the same
        // ordering applies: the current password is checked before the account's state is mentioned, or a
        // locked or disabled account answers "this id exists" to anyone who tries it.
        var verified = hasher.Verify(currentPassword, user.PasswordHash);
        var isLockedOut = user.IsLockedOut(clock.GetUtcNow().UtcDateTime);
        if (verified == MottePasswordVerifyResult.Failure)
        {
            if (!isLockedOut)
            {
                await RecordFailedAccessAsync(user, cancellationToken).ConfigureAwait(false);
            }

            return MotteResult.Failure(
                new MotteError("Identity.InvalidCurrentPassword", "The current password is incorrect."));
        }

        if (isLockedOut)
        {
            return MotteResult.Failure(new MotteError("Identity.LockedOut", "This account is temporarily locked."));
        }

        if (!user.IsEnabled)
        {
            return MotteResult.Failure(new MotteError("Identity.Disabled", "This account is disabled."));
        }

        if (policy.Validate(newPassword) is { } policyFailure)
        {
            return MotteResult.Failure(new MotteError("Identity.PasswordRejected", policyFailure));
        }

        user.PasswordHash = hasher.Hash(newPassword);

        // A password change must end other sessions, and the stamp is what refresh checks against.
        user.SecurityStamp = MotteIdentityText.RandomToken(options.Value.PasswordSaltSize);
        user.ConcurrencyStamp = MotteIdentityText.RandomToken(options.Value.PasswordSaltSize);
        user.AccessFailedCount = 0;
        user.LockoutEnd = null;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MotteResult.Success();
    }

    /// <inheritdoc />
    public async ValueTask<MotteResult> SetEnabledAsync(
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
            return MotteResult.Success();
        }

        user.IsEnabled = isEnabled;
        if (!isEnabled)
        {
            user.SecurityStamp = MotteIdentityText.RandomToken(options.Value.PasswordSaltSize);
        }

        user.ConcurrencyStamp = MotteIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (!isEnabled)
        {
            // A stamp rotation ends sessions, but the effective permission set is cached per subject and
            // outlives the stamp; disabling must drop it, not wait for the entry to expire.
            await InvalidateSubjectAsync(userId, cancellationToken).ConfigureAwait(false);
        }

        return MotteResult.Success();
    }

    /// <inheritdoc />
    public async ValueTask<MotteResult> SetLockoutEndAsync(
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

        user.ConcurrencyStamp = MotteIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MotteResult.Success();
    }

    /// <inheritdoc />
    public async ValueTask<MotteResult<string>> RenewSecurityStampAsync(
        long userId,
        CancellationToken cancellationToken = default)
    {
        var user = await db.Users.Where(candidate => candidate.Id == userId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return MotteResult<string>.Failure(
                new MotteError("Identity.UserNotFound", "The account was not found in this scope."));
        }

        user.SecurityStamp = MotteIdentityText.RandomToken(options.Value.PasswordSaltSize);
        user.ConcurrencyStamp = MotteIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MotteResult<string>.Success(user.SecurityStamp);
    }

    /// <inheritdoc />
    public async ValueTask<MotteResult> DeleteAsync(long userId, CancellationToken cancellationToken = default)
    {
        var user = await db.Users.Where(candidate => candidate.Id == userId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return NotFound();
        }

        db.Users.Remove(user);
        user.ConcurrencyStamp = MotteIdentityText.RandomToken(options.Value.PasswordSaltSize);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await InvalidateSubjectAsync(userId, cancellationToken).ConfigureAwait(false);
        return MotteResult.Success();
    }

    ValueTask InvalidateSubjectAsync(long userId, CancellationToken cancellationToken)
        => cache.InvalidateUserAsync(
            userId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            cancellationToken);

    async Task RecordFailedAccessAsync(MotteUser user, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;

        // Tracked, not a set-based increment: the audit sink observes entity writes, and a
        // failed sign-in is exactly the event a security review expects to find in the audit table. The
        // concurrency token makes parallel guessing safe to retry, so no attempt is lost and the caller
        // never sees an exception that is not its own problem.
        for (var attempt = 0; ; attempt++)
        {
            if (user.LockoutEnd is { } expiry && expiry <= now)
            {
                // The penalty window has passed, so the failures that filled it stop counting. Left alone,
                // the counter stays at the threshold for the life of the account and one guess per window
                // re-locks it indefinitely — a denial of service costing the attacker a single request each
                // window, and the framework deliberately does not rate limit these endpoints.
                user.AccessFailedCount = 0;
                user.LockoutEnd = null;
            }

            user.AccessFailedCount++;
            if (settings.IsLockoutEnabled && user.AccessFailedCount >= settings.MaxFailedAccessAttempts)
            {
                user.LockoutEnd = now.Add(settings.LockoutDuration);
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (global::QuickSql.DbUpdateConcurrencyException exception) when (attempt < 2 && exception.DatabaseValues is { } database)
            {
                // Rebase on the value another writer committed rather than the one this scope read.
                user.AccessFailedCount = Convert.ToInt32(
                    database.TryGetValue(nameof(MotteUser.AccessFailedCount), out var stored) ? stored : user.AccessFailedCount,
                    System.Globalization.CultureInfo.InvariantCulture);
                user.ConcurrencyStamp = MotteIdentityText.RandomToken(settings.PasswordSaltSize);
            }
        }
    }
    async ValueTask<MotteUser?> FindNormalizedAsync(string normalizedUserName, CancellationToken cancellationToken)
        => string.IsNullOrEmpty(normalizedUserName)
            ? null
            : await db.Users.Where(candidate => candidate.NormalizedUserName == normalizedUserName)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

    async ValueTask<bool> SaveUniqueAsync(MotteUser user, string normalized, CancellationToken cancellationToken)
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

    static MotteResult<MotteUser> DuplicateName()
        => MotteResult<MotteUser>.Failure(
            new MotteError("Identity.UserNameAlreadyExists", "That user name is already taken."));

    static MotteResult<MotteUser> InvalidCredentials()
        => MotteResult<MotteUser>.Failure(
            new MotteError("Identity.InvalidCredentials", "User name or password is incorrect."));

    static MotteResult NotFound()
        => MotteResult.Failure(new MotteError("Identity.UserNotFound", "The account was not found in this scope."));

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
