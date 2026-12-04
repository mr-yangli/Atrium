using Atrium.AspNetCore.Http;
using Atrium.Identity;

namespace Atrium.Authentication.Jwt;

/// <inheritdoc />
public sealed class AtriumAuthApplicationService(
    IAtriumUserManager users,
    IAtriumRoleManager roles,
    IAtriumAccessTokenIssuer tokens,
    IAtriumRefreshTokenService refreshTokens) : IAtriumAuthApplicationService
{
    /// <summary>Exchanges credentials for an access token and a refresh token.</summary>
    public async ValueTask<AtriumAuthTokenResponse> LoginAsync(
        AtriumLoginRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var validated = await users.ValidateCredentialsAsync(request.UserName, request.Password, cancellationToken)
            .ConfigureAwait(false);
        if (validated.IsFailure)
        {
            throw new AtriumHttpException(
                RefusalStatus(validated.Error.Code),
                validated.Error.Code,
                validated.Error.Message);
        }

        return await IssueAsync(validated.Value, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Rotates a refresh token and issues a new access token.</summary>
    public async ValueTask<AtriumAuthTokenResponse> RefreshAsync(
        AtriumRefreshRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var redeemed = await refreshTokens.RedeemAsync(request.RefreshToken, cancellationToken).ConfigureAwait(false);
        if (redeemed.IsFailure)
        {
            throw new AtriumHttpException(401, redeemed.Error.Code, redeemed.Error.Message);
        }

        // The successor token came out of the rotation itself; issuing another would strand it.
        var user = await users.FindByIdAsync(redeemed.Value.UserId, cancellationToken).ConfigureAwait(false)
            ?? throw new AtriumHttpException(401, "Identity.UserNotFound", "The account was not found in this scope.");
        var roleNames = await roles.GetRoleNamesAsync(user.Id, cancellationToken).ConfigureAwait(false);
        var access = tokens.Issue(user, roleNames);
        return new AtriumAuthTokenResponse(access.Token, access.ExpiresAtUtc, redeemed.Value.Token);
    }

    /// <summary>Revokes the presented refresh token and rotates the account's security stamp.</summary>
    public async ValueTask LogoutAsync(AtriumRefreshRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await refreshTokens.RevokeAsync(request.RefreshToken, "sign-out", cancellationToken).ConfigureAwait(false);
    }

    async ValueTask<AtriumAuthTokenResponse> IssueAsync(AtriumUser user, CancellationToken cancellationToken)
    {
        var roleNames = await roles.GetRoleNamesAsync(user.Id, cancellationToken).ConfigureAwait(false);
        var access = tokens.Issue(user, roleNames);
        var refresh = await refreshTokens.IssueAsync(user.Id, cancellationToken).ConfigureAwait(false);
        if (refresh.IsFailure)
        {
            throw new AtriumHttpException(403, refresh.Error.Code, refresh.Error.Message);
        }

        return new AtriumAuthTokenResponse(access.Token, access.ExpiresAtUtc, refresh.Value.Token);
    }

    /// <summary>
    /// Bad credentials are an authentication failure, while a disabled or locked account is a known
    /// account that may not proceed, so the two keep different statuses.
    /// </summary>
    static int RefusalStatus(string code) => code switch
    {
        "Identity.InvalidCredentials" => 401,
        "Identity.LockedOut" => 423,
        "Identity.Disabled" => 403,
        _ => 401,
    };
}
