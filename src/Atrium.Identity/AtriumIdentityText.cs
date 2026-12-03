using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Atrium.Identity;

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
