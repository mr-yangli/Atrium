using Microsoft.Extensions.Options;
using Atrium.Identity;

namespace Atrium.Authentication.Jwt;

/// <summary>One HMAC signing key and the period it may be used.</summary>
public sealed class AtriumJwtSigningKey
{
    /// <summary>Key identifier written into the token header, so rotation does not invalidate issued tokens.</summary>
    public required string KeyId { get; init; }

    /// <summary>Base64 encoded secret; at least 32 bytes after decoding for HS256.</summary>
    public required string Base64Secret { get; init; }

    /// <summary>Whether new tokens are signed with this key. Exactly one key must be active.</summary>
    public bool IsActiveForSigning { get; init; }

    /// <summary>Optional UTC date from which the key may validate tokens.</summary>
    public DateTime? NotBeforeUtc { get; init; }

    /// <summary>Optional UTC date after which the key no longer validates tokens.</summary>
    public DateTime? ExpiresUtc { get; init; }
}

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

/// <summary>An issued access token.</summary>
/// <param name="Token">Compact serialization.</param>
/// <param name="ExpiresAtUtc">Absolute expiry.</param>
public readonly record struct AtriumAccessToken(string Token, DateTime ExpiresAtUtc);

/// <summary>Creates and validates the framework's access tokens.</summary>
/// <remarks>
/// Only the minimum stable claims are issued. Permissions are resolved from stored grants on each request,
/// because a claim cannot be revoked once a token is in the wild, and a growing permission list would leak
/// the application's role model into every client.
/// </remarks>
public interface IAtriumAccessTokenIssuer
{
    /// <summary>Signs an access token for an account.</summary>
    AtriumAccessToken Issue(AtriumUser user, IReadOnlyList<string> roleNames);

    /// <summary>
    /// Validates a token against the configured issuer, audience, keys, and lifetime, and returns the
    /// account it names. Validation is cryptographic only: the security stamp is compared when a refresh
    /// token is redeemed, so a revocation takes effect within one short access token lifetime.
    /// </summary>
    ValueTask<AtriumTokenValidationResult> ValidateAsync(
        string token,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Builds the parameters the ASP.NET Core bearer handler validates with, including the accepted
    /// algorithms and every key still inside its rotation window.
    /// </summary>
    Microsoft.IdentityModel.Tokens.TokenValidationParameters CreateValidationParameters();
}

/// <summary>Outcome of validating an access token.</summary>
/// <param name="IsValid">Whether the token may be trusted.</param>
/// <param name="UserId">Account identifier, when valid.</param>
/// <param name="TenantId">Tenant the token was issued for, when present.</param>
/// <param name="Failure">Safe failure reason; never the signature material.</param>
public readonly record struct AtriumTokenValidationResult(
    bool IsValid,
    long? UserId,
    long? TenantId,
    string? Failure = null)
{
    /// <summary>A refused token.</summary>
    public static AtriumTokenValidationResult Invalid(string failure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failure);
        return new AtriumTokenValidationResult(false, null, null, failure);
    }
}
