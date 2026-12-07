namespace Motte.Authentication.Jwt;

/// <summary>An issued access token.</summary>
/// <param name="Token">Compact serialization.</param>
/// <param name="ExpiresAtUtc">Absolute expiry.</param>
public readonly record struct MotteAccessToken(string Token, DateTime ExpiresAtUtc);
