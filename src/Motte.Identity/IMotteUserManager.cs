using Motte.Results;

namespace Motte.Identity;

/// <summary>
/// Creates and validates framework accounts.
/// </summary>
/// <remarks>
/// Every operation runs inside the ambient tenant, so an account created in a tenant scope belongs to that
/// tenant and a host scope manages host accounts. Failures are returned as <see cref="MotteResult{T}"/>
/// with stable codes; a failed credential check never says whether the account exists.
/// </remarks>
public interface IMotteUserManager
{
    /// <summary>Creates an account with a password that satisfies policy.</summary>
    ValueTask<MotteResult<MotteUser>> CreateAsync(
        string userName,
        string password,
        string? email = null,
        string? displayName = null,
        CancellationToken cancellationToken = default);

    /// <summary>Finds an account by identifier within the ambient tenant.</summary>
    ValueTask<MotteUser?> FindByIdAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Finds an account by name within the ambient tenant.</summary>
    ValueTask<MotteUser?> FindByNameAsync(string userName, CancellationToken cancellationToken = default);

    /// <summary>Lists accounts ordered by name.</summary>
    ValueTask<IReadOnlyList<MotteUser>> ListAsync(int take, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks a password, applying lockout counting and resetting it on success.
    /// </summary>
    ValueTask<MotteResult<MotteUser>> ValidateCredentialsAsync(
        string userName,
        string password,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes a password and rotates the security stamp, which invalidates issued refresh tokens.
    /// </summary>
    ValueTask<MotteResult> ChangePasswordAsync(
        long userId,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default);

    /// <summary>Sets whether the account may authenticate.</summary>
    ValueTask<MotteResult> SetEnabledAsync(
        long userId,
        bool isEnabled,
        CancellationToken cancellationToken = default);

    /// <summary>Clears or sets a lockout.</summary>
    ValueTask<MotteResult> SetLockoutEndAsync(
        long userId,
        DateTime? lockoutEndUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Rotates the security stamp, invalidating tokens that carry the previous value.</summary>
    ValueTask<MotteResult<string>> RenewSecurityStampAsync(
        long userId,
        CancellationToken cancellationToken = default);

    /// <summary>Logically deletes an account and revokes its role memberships from the read path.</summary>
    ValueTask<MotteResult> DeleteAsync(long userId, CancellationToken cancellationToken = default);
}
