using Motte.AspNetCore.Http;
using Motte.Identity;

namespace Motte.Authentication.Jwt;

/// <inheritdoc />
public sealed class MotteAuthApplicationService(
    IMotteUserManager users,
    IMotteRoleManager roles,
    IMotteAccessTokenIssuer tokens,
    IMotteRefreshTokenService refreshTokens) : IMotteAuthApplicationService
{
    /// <summary>Exchanges credentials for an access token and a refresh token.</summary>
    public async ValueTask<MotteAuthTokenResponse> LoginAsync(
        MotteLoginRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var validated = await users.ValidateCredentialsAsync(request.UserName, request.Password, cancellationToken)
            .ConfigureAwait(false);
        if (validated.IsFailure)
        {
            throw new MotteHttpException(
                RefusalStatus(validated.Error.Code),
                validated.Error.Code,
                validated.Error.Message);
        }

        return await IssueAsync(validated.Value, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Rotates a refresh token and issues a new access token.</summary>
    public async ValueTask<MotteAuthTokenResponse> RefreshAsync(
        MotteRefreshRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var redeemed = await refreshTokens.RedeemAsync(request.RefreshToken, cancellationToken).ConfigureAwait(false);
        if (redeemed.IsFailure)
        {
            throw new MotteHttpException(401, redeemed.Error.Code, redeemed.Error.Message);
        }

        // The successor token came out of the rotation itself; issuing another would strand it.
        var user = await users.FindByIdAsync(redeemed.Value.UserId, cancellationToken).ConfigureAwait(false)
            ?? throw new MotteHttpException(401, "Identity.UserNotFound", "The account was not found in this scope.");
        var roleNames = await roles.GetRoleNamesAsync(user.Id, cancellationToken).ConfigureAwait(false);
        var access = tokens.Issue(user, roleNames);
        return new MotteAuthTokenResponse(access.Token, access.ExpiresAtUtc, redeemed.Value.Token);
    }

    /// <summary>
    /// Revokes the presented refresh token only. Signing out one device must not end the other sessions of
    /// the account; <see cref="IMotteUserManager.RenewSecurityStampAsync"/> is what does that, and a refresh
    /// checks the stamp, so rotating it lands every lineage at once.
    /// </summary>
    public async ValueTask LogoutAsync(MotteRefreshRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await refreshTokens.RevokeAsync(request.RefreshToken, "sign-out", cancellationToken).ConfigureAwait(false);
    }

    async ValueTask<MotteAuthTokenResponse> IssueAsync(MotteUser user, CancellationToken cancellationToken)
    {
        var roleNames = await roles.GetRoleNamesAsync(user.Id, cancellationToken).ConfigureAwait(false);
        var access = tokens.Issue(user, roleNames);
        var refresh = await refreshTokens.IssueAsync(user.Id, cancellationToken).ConfigureAwait(false);
        if (refresh.IsFailure)
        {
            throw new MotteHttpException(403, refresh.Error.Code, refresh.Error.Message);
        }

        return new MotteAuthTokenResponse(access.Token, access.ExpiresAtUtc, refresh.Value.Token);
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
