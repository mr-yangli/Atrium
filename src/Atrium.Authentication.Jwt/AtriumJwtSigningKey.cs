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
