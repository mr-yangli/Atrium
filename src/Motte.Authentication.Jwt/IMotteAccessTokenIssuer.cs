using Motte.Identity;

namespace Motte.Authentication.Jwt;

/// <summary>Creates and validates the framework's access tokens.</summary>
/// <remarks>
/// Only the minimum stable claims are issued. Permissions are resolved from stored grants on each request,
/// because a claim cannot be revoked once a token is in the wild, and a growing permission list would leak
/// the application's role model into every client.
/// </remarks>
public interface IMotteAccessTokenIssuer
{
    /// <summary>Signs an access token for an account.</summary>
    MotteAccessToken Issue(MotteUser user, IReadOnlyList<string> roleNames);

    /// <summary>
    /// Validates a token against the configured issuer, audience, keys, and lifetime, and returns the
    /// account it names. Validation is cryptographic only: the security stamp is compared when a refresh
    /// token is redeemed, so a revocation takes effect within one short access token lifetime.
    /// </summary>
    ValueTask<MotteTokenValidationResult> ValidateAsync(
        string token,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Builds the parameters the ASP.NET Core bearer handler validates with, including the accepted
    /// algorithms and every key still inside its rotation window.
    /// </summary>
    Microsoft.IdentityModel.Tokens.TokenValidationParameters CreateValidationParameters();
}
