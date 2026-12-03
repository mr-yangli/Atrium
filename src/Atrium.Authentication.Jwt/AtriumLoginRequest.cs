using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Atrium.AspNetCore.Http;
using Atrium.AspNetCore.HttpApi;
using Atrium.Identity;

namespace Atrium.Authentication.Jwt;

/// <summary>Credentials presented at sign-in.</summary>
/// <param name="UserName">Account name.</param>
/// <param name="Password">Password, sent over TLS and never logged.</param>
public sealed record AtriumLoginRequest
{
    [Required]
    [StringLength(64)]
    public string UserName { get; init; } = string.Empty;

    [Required]
    [StringLength(128)]
    public string Password { get; init; } = string.Empty;
}
