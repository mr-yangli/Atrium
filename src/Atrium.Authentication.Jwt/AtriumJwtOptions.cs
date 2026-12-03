using Microsoft.Extensions.Options;
using Atrium.Identity;

namespace Atrium.Authentication.Jwt;

/// <summary>JWT issuance and validation settings.</summary>
public sealed class AtriumJwtOptions
{
    /// <summary>Claim carrying the account's security stamp, so a rotation strands refresh tokens.</summary>
    public const string SecurityStampClaim = "sst";

    /// <summary>Required issuer, compared exactly.</summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>Required audience, compared exactly.</summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>Access token lifetime. Short by design: revocation runs through refresh, not validation.</summary>
    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Tolerance applied to expiry and not-before checks.</summary>
    public TimeSpan ClockSkew { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Keys used to sign and validate, allowing an old key to stay valid while a new one signs.</summary>
    public List<AtriumJwtSigningKey> SigningKeys { get; } = [];

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Issuer);
        ArgumentException.ThrowIfNullOrWhiteSpace(Audience);
        if (AccessTokenLifetime <= TimeSpan.Zero || AccessTokenLifetime > TimeSpan.FromHours(1))
        {
            throw new ArgumentOutOfRangeException(
                nameof(AccessTokenLifetime),
                null,
                "An access token must live between zero and one hour; revocation depends on refresh.");
        }

        if (ClockSkew < TimeSpan.Zero || ClockSkew > TimeSpan.FromMinutes(5))
        {
            throw new ArgumentOutOfRangeException(
                nameof(ClockSkew),
                null,
                "JWT clock skew must be between zero and five minutes.");
        }

        if (SigningKeys.Count == 0)
        {
            throw new InvalidOperationException(
                "No JWT signing key is configured. Load keys from protected configuration, never from source.");
        }

        var active = 0;
        var identifiers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in SigningKeys)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key.KeyId);
            if (!identifiers.Add(key.KeyId))
            {
                throw new InvalidOperationException($"JWT key identifier '{key.KeyId}' is registered twice.");
            }

            if (key.Base64Secret is null || key.Base64Secret.Length == 0)
            {
                throw new InvalidOperationException($"JWT key '{key.KeyId}' has no secret.");
            }

            byte[] secret;
            try
            {
                secret = Convert.FromBase64String(key.Base64Secret);
            }
            catch (FormatException)
            {
                throw new InvalidOperationException($"JWT key '{key.KeyId}' is not base64 encoded.");
            }

            if (secret.Length < 32)
            {
                throw new InvalidOperationException(
                    $"JWT key '{key.KeyId}' must be at least 32 bytes to sign HS256 tokens.");
            }

            if (key.IsActiveForSigning)
            {
                active++;
            }

            if (key.NotBeforeUtc is { } notBefore && key.ExpiresUtc is { } expires && expires <= notBefore)
            {
                throw new InvalidOperationException($"JWT key '{key.KeyId}' expires before it becomes valid.");
            }
        }

        if (active != 1)
        {
            throw new InvalidOperationException(
                $"Exactly one JWT signing key must be active for signing, but {active} are marked active.");
        }
    }
}
