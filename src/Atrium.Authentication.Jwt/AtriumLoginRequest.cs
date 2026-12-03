using System.ComponentModel.DataAnnotations;

namespace Atrium.Authentication.Jwt;

/// <summary>Credentials presented at sign-in.</summary>
public sealed record AtriumLoginRequest
{
    /// <summary>Account name.</summary>
    [Required]
    [StringLength(64)]
    public string UserName { get; init; } = string.Empty;

    /// <summary>Password, sent over TLS and never logged.</summary>
    [Required]
    [StringLength(128)]
    public string Password { get; init; } = string.Empty;
}
