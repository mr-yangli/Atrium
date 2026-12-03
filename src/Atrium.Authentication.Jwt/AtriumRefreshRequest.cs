using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Atrium.AspNetCore.Http;
using Atrium.AspNetCore.HttpApi;
using Atrium.Identity;

namespace Atrium.Authentication.Jwt;

/// <summary>A refresh token presented for rotation or revocation.</summary>
/// <param name="RefreshToken">Opaque value returned by a previous issue or refresh.</param>
public sealed record AtriumRefreshRequest
{
    [Required]
    [StringLength(256)]
    public string RefreshToken { get; init; } = string.Empty;
}
