using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Atrium.AspNetCore.Http;
using Atrium.AspNetCore.HttpApi;
using Atrium.Identity;

namespace Atrium.Authentication.Jwt;

/// <summary>Access and refresh material returned to the client.</summary>
/// <param name="AccessToken">JWT to present as a bearer token.</param>
/// <param name="ExpiresAtUtc">When the access token stops being accepted.</param>
/// <param name="RefreshToken">Single-use token for the next rotation.</param>
/// <param name="TokenType">Bearer scheme name, so clients can build the header without guessing.</param>
public sealed record AtriumAuthTokenResponse(
    string AccessToken,
    DateTime ExpiresAtUtc,
    string RefreshToken,
    string TokenType = "Bearer");
