namespace Motte.Identity;

/// <summary>Identity policy settings.</summary>
public sealed class MotteIdentityOptions
{
    /// <summary>Shortest accepted password.</summary>
    public int PasswordMinLength { get; set; } = 10;

    /// <summary>Whether a password must contain a digit.</summary>
    public bool PasswordRequireDigit { get; set; } = true;

    /// <summary>Whether a password must contain an upper-case letter.</summary>
    public bool PasswordRequireUppercase { get; set; } = true;

    /// <summary>Whether a password must contain a lower-case letter.</summary>
    public bool PasswordRequireLowercase { get; set; } = true;

    /// <summary>
    /// PBKDF2-SHA256 iterations for new hashes. Older hashes stay verifiable because the iteration count
    /// is stored with each digest, so raising this value only affects the next password change.
    /// </summary>
    public int PasswordIterations { get; set; } = 600_000;

    /// <summary>Salt size in bytes.</summary>
    public int PasswordSaltSize { get; set; } = 16;

    /// <summary>Derived key size in bytes.</summary>
    public int PasswordKeySize { get; set; } = 32;

    /// <summary>Whether repeated failed logins lock the account.</summary>
    public bool IsLockoutEnabled { get; set; } = true;

    /// <summary>Failed attempts tolerated before lockout.</summary>
    public int MaxFailedAccessAttempts { get; set; } = 5;

    /// <summary>How long an account stays locked after the failures accumulate.</summary>
    public TimeSpan LockoutDuration { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Refresh token lifetime.</summary>
    public TimeSpan RefreshTokenLifetime { get; set; } = TimeSpan.FromDays(14);

    /// <summary>Entropy of an issued refresh token, in bytes.</summary>
    public int RefreshTokenSize { get; set; } = 32;

    /// <summary>
    /// Gets or sets whether presenting an already redeemed token revokes the rest of its family. Turning
    /// this off leaves a stolen-and-replayed token valid until it expires.
    /// </summary>
    public bool RevokeFamilyOnReuse { get; set; } = true;

    internal void Validate()
    {
        if (PasswordMinLength < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(PasswordMinLength), PasswordMinLength, "Password minimum length must be positive.");
        }

        if (PasswordIterations < 1_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(PasswordIterations),
                PasswordIterations,
                "PBKDF2 iterations below 1000 are not a defensible work factor.");
        }

        // Both ends of this range come from consumers, not from taste: MotteIdentityText.RandomToken refuses
        // fewer than 16 bytes, and 48 is the largest input whose base64url form still fits the 64-character
        // SecurityStamp / ConcurrencyStamp columns. A wider range passes ValidateOnStart and then fails on
        // the first user created.
        if (PasswordSaltSize is < 16 or > 48 || PasswordKeySize is < 16 or > 64)
        {
            throw new ArgumentOutOfRangeException(null, "Password salt size must be 16..48 and key size 16..64 bytes.");
        }

        if (MaxFailedAccessAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxFailedAccessAttempts), MaxFailedAccessAttempts, "Lockout threshold must be positive.");
        }

        if (LockoutDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(LockoutDuration), null, "Lockout duration must be positive.");
        }

        if (RefreshTokenLifetime <= TimeSpan.Zero || RefreshTokenSize < 16)
        {
            throw new ArgumentOutOfRangeException(null, "Refresh token lifetime must be positive and its size at least 16 bytes.");
        }
    }
}
