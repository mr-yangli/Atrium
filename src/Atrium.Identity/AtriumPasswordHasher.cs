using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Atrium.Identity;

/// <summary>Outcome of verifying a password against a stored digest.</summary>
public enum AtriumPasswordVerifyResult
{
    /// <summary>Incorrect password, malformed digest, or empty stored value.</summary>
    Failure = 0,

    /// <summary>Correct password stored under the current work factor.</summary>
    Success = 1,

    /// <summary>
    /// Correct password, but stored with an older iteration count. Callers should re-hash and save, which
    /// is how raising <see cref="AtriumIdentityOptions.PasswordIterations"/> actually protects old rows.
    /// </summary>
    SuccessNeedsRehash = 2,
}

/// <summary>
/// PBKDF2-SHA256 password digests with the work factor stored inside the digest.
/// </summary>
/// <remarks>
/// <para>
/// The format is <c>pbkdf2-sha256;{version};{iterations};{salt};{digest}</c> with base64 payload segments.
/// Storing the iteration count per row means a parameter increase never invalidates an existing password,
/// and the value can be raised without a migration.
/// </para>
/// <para>
/// This is deliberately a standard construction rather than a framework-designed scheme, and it is not
/// an identity provider: it only turns a password into a verifiable digest.
/// </para>
/// </remarks>
public interface IAtriumPasswordHasher
{
    /// <summary>Hashes a password with the configured work factor.</summary>
    string Hash(string password);

    /// <summary>Verifies a password against a stored digest in constant time.</summary>
    AtriumPasswordVerifyResult Verify(string password, string storedHash);
}

/// <inheritdoc />
public sealed class AtriumPasswordHasher(IOptions<AtriumIdentityOptions> options) : IAtriumPasswordHasher
{
    const string Scheme = "pbkdf2-sha256";
    const int Version = 1;
    static readonly char[] Separator = [';'];

    public string Hash(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        var settings = options.Value;
        var salt = RandomNumberGenerator.GetBytes(settings.PasswordSaltSize);
        var digest = Rfc2898DeriveBytes.Pbkdf2(
            password,
            salt,
            settings.PasswordIterations,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            settings.PasswordKeySize);
        try
        {
            return string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{Scheme};{Version};{settings.PasswordIterations};{Convert.ToBase64String(salt)};{Convert.ToBase64String(digest)}");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(digest);
        }
    }

    public AtriumPasswordVerifyResult Verify(string password, string storedHash)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrWhiteSpace(storedHash))
        {
            return AtriumPasswordVerifyResult.Failure;
        }

        var segments = storedHash.Split(Separator);
        if (segments.Length != 5 || segments[0] != Scheme)
        {
            // A digest this code did not produce cannot be trusted as a verification result.
            return AtriumPasswordVerifyResult.Failure;
        }

        if (!int.TryParse(segments[1], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var version)
            || version != Version
            || !int.TryParse(segments[2], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var iterations)
            || iterations < 1)
        {
            return AtriumPasswordVerifyResult.Failure;
        }

        byte[] salt;
        byte[] expected;
        try
        {
            salt = Convert.FromBase64String(segments[3]);
            expected = Convert.FromBase64String(segments[4]);
        }
        catch (FormatException)
        {
            return AtriumPasswordVerifyResult.Failure;
        }

        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        try
        {
            var matched = CryptographicOperations.FixedTimeEquals(actual, expected);
            if (!matched)
            {
                return AtriumPasswordVerifyResult.Failure;
            }

            return iterations < options.Value.PasswordIterations
                ? AtriumPasswordVerifyResult.SuccessNeedsRehash
                : AtriumPasswordVerifyResult.Success;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(actual);
        }
    }
}

/// <summary>Password composition policy.</summary>
public interface IAtriumPasswordPolicy
{
    /// <summary>Returns a failure message when the password does not meet policy, otherwise <see langword="null"/>.</summary>
    string? Validate(string? password);
}

/// <inheritdoc />
public sealed class AtriumPasswordPolicy(IOptions<AtriumIdentityOptions> options) : IAtriumPasswordPolicy
{
    /// <inheritdoc />
    public string? Validate(string? password)
    {
        var settings = options.Value;
        if (string.IsNullOrEmpty(password) || password.Length < settings.PasswordMinLength)
        {
            return $"The password must be at least {settings.PasswordMinLength} characters long.";
        }

        var hasDigit = false;
        var hasUpper = false;
        var hasLower = false;
        foreach (var character in password)
        {
            hasDigit |= char.IsAsciiDigit(character);
            hasUpper |= char.IsAsciiLetterUpper(character);
            hasLower |= char.IsAsciiLetterLower(character);
        }

        if (settings.PasswordRequireDigit && !hasDigit)
        {
            return "The password must contain a digit.";
        }

        if (settings.PasswordRequireUppercase && !hasUpper)
        {
            return "The password must contain an upper-case letter.";
        }

        if (settings.PasswordRequireLowercase && !hasLower)
        {
            return "The password must contain a lower-case letter.";
        }

        return null;
    }
}

static class AtriumIdentityText
{
    /// <summary>Normalizes a name for case-insensitive uniqueness across database engines.</summary>
    internal static string Normalize(string value) => value.Trim().ToUpperInvariant();

    internal static string RandomToken(int bytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bytes, 16);
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    internal static string Digest(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        try
        {
            return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
