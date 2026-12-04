using System.Security.Cryptography;
using Microsoft.Extensions.Options;

using Atrium.Conventions;
using Microsoft.Extensions.DependencyInjection;

namespace Atrium.Identity;

/// <inheritdoc />
[AtriumRegisterServices(ServiceLifetime.Singleton)]
public sealed class AtriumPasswordHasher(IOptions<AtriumIdentityOptions> options) : IAtriumPasswordHasher
{
    const string Scheme = "pbkdf2-sha256";
    const int Version = 1;
    static readonly char[] Separator = [';'];
    string? _dummyHash;

    /// <summary>
    /// A digest of a value nobody can present, produced with the same parameters as a real hash.
    /// </summary>
    /// <remarks>
    /// Credential endpoints verify against this when the account does not exist, so that "no such user"
    /// cannot be distinguished from "wrong password" by response time. Without it, an unknown name returns
    /// in milliseconds while a known one costs the full PBKDF2 work, which is an account list for anyone
    /// who can measure.
    /// </remarks>
    public string DummyHash => _dummyHash ??= Hash("atrium-timing-equalization");

    /// <summary>Hashes a password with the configured version and iteration count, embedding both so an upgrade is detectable at verify time.</summary>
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

    /// <summary>Checks a password against a stored digest, reporting whether the stored form should be upgraded. Comparison is constant-time over the digest.</summary>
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
