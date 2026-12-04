using System.Globalization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;
using Atrium.Identity;
using Atrium.MultiTenancy;
using Atrium.Security;

using Atrium.Conventions;
using Microsoft.Extensions.DependencyInjection;

namespace Atrium.Authentication.Jwt;

/// <inheritdoc />
[AtriumRegisterServices(ServiceLifetime.Singleton)]
public sealed class AtriumAccessTokenIssuer : IAtriumAccessTokenIssuer
{
    const string RoleClaimType = "role";
    const string NameClaimType = "name";
    static readonly string[] AllowedAlgorithms = [SecurityAlgorithms.HmacSha256];

    readonly JsonWebTokenHandler _handler = new();
    readonly AtriumJwtOptions _settings;
    readonly TimeProvider _clock;

    /// <summary>Creates the issuer.</summary>
    public AtriumAccessTokenIssuer(IOptions<AtriumJwtOptions> options, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(options);
        _settings = options.Value;
        _settings.Validate();
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>Mints an access token carrying subject, tenant, and roles.</summary>
    public AtriumAccessToken Issue(AtriumUser user, IReadOnlyList<string> roleNames)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(roleNames);
        if (user.Id <= 0 || string.IsNullOrWhiteSpace(user.SecurityStamp))
        {
            throw new ArgumentException("An account needs an identifier and a security stamp before issuing a token.", nameof(user));
        }

        var key = RequireSigningKey();
        var issuedAt = _clock.GetUtcNow();
        var expiresAt = issuedAt.UtcDateTime.Add(_settings.AccessTokenLifetime);
        var identity = new ClaimsIdentity(AtriumSecurityConstants.AuthenticationType, NameClaimType, RoleClaimType);
        identity.AddClaim(new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString(CultureInfo.InvariantCulture)));
        identity.AddClaim(new Claim(NameClaimType, user.UserName));
        foreach (var role in roleNames)
        {
            identity.AddClaim(new Claim(RoleClaimType, role));
        }

        if (user.TenantId is { } tenantId)
        {
            identity.AddClaim(new Claim(AtriumTenantClaimTypes.TenantId, tenantId.ToString(CultureInfo.InvariantCulture)));
        }

        // The stamp travels with the token so a refresh can detect that credentials or membership moved.
        identity.AddClaim(new Claim(AtriumJwtOptions.SecurityStampClaim, user.SecurityStamp));

        var descriptor = new SecurityTokenDescriptor
        {
            Subject = identity,
            Issuer = _settings.Issuer,
            Audience = _settings.Audience,
            NotBefore = issuedAt.UtcDateTime,
            Expires = expiresAt,
            // The header kid comes from the key identifier, so a rotated key still validates issued tokens.
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
        };

        return new AtriumAccessToken(_handler.CreateToken(descriptor), expiresAt);
    }

    /// <summary>Validates signature, lifetime, issuer, audience, and algorithm. The algorithm is pinned rather than read from the header, which is what rejects <c>alg=none</c> and key-type substitution.</summary>
    public async ValueTask<AtriumTokenValidationResult> ValidateAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        cancellationToken.ThrowIfCancellationRequested();

        var result = await _handler.ValidateTokenAsync(token, CreateValidationParameters()).ConfigureAwait(false);
        if (!result.IsValid || result.ClaimsIdentity is not { } identity)
        {
            // The IdentityModel reason may quote token content, so only a stable statement is returned.
            return AtriumTokenValidationResult.Invalid("The access token failed validation.");
        }

        var subject = identity.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
            ?? identity.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!long.TryParse(subject, NumberStyles.Integer, CultureInfo.InvariantCulture, out var userId))
        {
            return AtriumTokenValidationResult.Invalid("The access token has no account identifier.");
        }

        var tenantClaim = identity.FindFirst(AtriumTenantClaimTypes.TenantId)?.Value;
        long? tenantId = null;
        if (!string.IsNullOrWhiteSpace(tenantClaim))
        {
            if (!long.TryParse(tenantClaim, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedTenant))
            {
                return AtriumTokenValidationResult.Invalid("The access token carries an invalid tenant claim.");
            }

            tenantId = parsedTenant;
        }

        return new AtriumTokenValidationResult(true, userId, tenantId);
    }

    /// <inheritdoc />
    public TokenValidationParameters CreateValidationParameters() => new()
    {
        ValidateIssuer = true,
        ValidIssuer = _settings.Issuer,
        ValidateAudience = true,
        ValidAudience = _settings.Audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKeys = ValidationKeys(),
        TryAllIssuerSigningKeys = true,
        ValidAlgorithms = AllowedAlgorithms,
        ValidateLifetime = true,
        RequireExpirationTime = true,
        ClockSkew = _settings.ClockSkew,
        NameClaimType = NameClaimType,
        RoleClaimType = RoleClaimType,
        SaveSigninToken = false,
    };

    SymmetricSecurityKey RequireSigningKey()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        AtriumJwtSigningKey? selected = null;
        foreach (var candidate in _settings.SigningKeys)
        {
            if (!candidate.IsActiveForSigning)
            {
                continue;
            }

            if (!IsWithinWindow(candidate, now))
            {
                throw new InvalidOperationException($"JWT signing key '{candidate.KeyId}' is not usable at this time.");
            }

            selected = candidate;
        }

        return selected is null
            ? throw new InvalidOperationException("No active JWT signing key is configured.")
            : CreateKey(selected);
    }

    IEnumerable<SymmetricSecurityKey> ValidationKeys()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        foreach (var candidate in _settings.SigningKeys)
        {
            if (IsWithinWindow(candidate, now))
            {
                yield return CreateKey(candidate);
            }
        }
    }

    static bool IsWithinWindow(AtriumJwtSigningKey key, DateTime now)
        => (key.NotBeforeUtc is null || key.NotBeforeUtc <= now)
            && (key.ExpiresUtc is null || key.ExpiresUtc > now);

    static SymmetricSecurityKey CreateKey(AtriumJwtSigningKey key) => new(Convert.FromBase64String(key.Base64Secret))
    {
        KeyId = key.KeyId,
    };
}
