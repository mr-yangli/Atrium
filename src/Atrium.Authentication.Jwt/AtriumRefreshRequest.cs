using System.ComponentModel.DataAnnotations;

namespace Atrium.Authentication.Jwt;

/// <summary>A refresh token presented for rotation or revocation.</summary>
public sealed record AtriumRefreshRequest
{
    /// <summary>Opaque value returned by a previous issue or refresh.</summary>
    [Required]
    [StringLength(256)]
    public string RefreshToken { get; init; } = string.Empty;
}
