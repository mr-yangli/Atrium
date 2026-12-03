using Microsoft.Extensions.Options;
using Atrium.Identity;

namespace Atrium.Authentication.Jwt;

/// <summary>An issued access token.</summary>
/// <param name="Token">Compact serialization.</param>
/// <param name="ExpiresAtUtc">Absolute expiry.</param>
public readonly record struct AtriumAccessToken(string Token, DateTime ExpiresAtUtc);
