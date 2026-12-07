namespace Motte.Authentication.Jwt;

/// <summary>Outcome of validating an access token.</summary>
/// <param name="IsValid">Whether the token may be trusted.</param>
/// <param name="UserId">Account identifier, when valid.</param>
/// <param name="TenantId">Tenant the token was issued for, when present.</param>
/// <param name="Failure">Safe failure reason; never the signature material.</param>
public readonly record struct MotteTokenValidationResult(
    bool IsValid,
    long? UserId,
    long? TenantId,
    string? Failure = null)
{
    /// <summary>A refused token.</summary>
    public static MotteTokenValidationResult Invalid(string failure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failure);
        return new MotteTokenValidationResult(false, null, null, failure);
    }
}
