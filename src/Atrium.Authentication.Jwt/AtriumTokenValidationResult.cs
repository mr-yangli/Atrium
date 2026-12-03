using Microsoft.Extensions.Options;
using Atrium.Identity;

namespace Atrium.Authentication.Jwt;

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
