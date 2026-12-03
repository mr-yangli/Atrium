namespace Atrium.AspNetCore.Crypto;

/// <summary>Limits and clock tolerance for encrypted JSON payloads.</summary>
public sealed class AtriumPayloadProtectionOptions
{
    /// <summary>Gets or sets the maximum plaintext size for an individual request or response.</summary>
    public int MaxPayloadBytes { get; set; } = 1024 * 1024;

    /// <summary>Gets or sets the accepted request timestamp skew and replay window.</summary>
    public TimeSpan AllowedClockSkew { get; set; } = TimeSpan.FromMinutes(2);
}
