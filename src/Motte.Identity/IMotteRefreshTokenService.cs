using Motte.Results;

namespace Motte.Identity;

/// <summary>
/// Issues, rotates, and revokes refresh tokens.
/// </summary>
/// <remarks>
/// <para>
/// A token is single use: redemption marks the presented row replaced and issues a successor in the same
/// family. Presenting a row that was already replaced therefore proves the value leaked, and the whole
/// family is revoked so the attacker's chain dies with the honest client's.
/// </para>
/// <para>
/// The stored security stamp ties a chain to the account state that issued it. Changing a password,
/// disabling an account, or changing membership rotates the stamp and strands every outstanding token.
/// </para>
/// </remarks>
public interface IMotteRefreshTokenService
{
    /// <summary>Issues a token for an account in the ambient tenant.</summary>
    ValueTask<MotteResult<MotteRefreshTokenTicket>> IssueAsync(
        long userId,
        CancellationToken cancellationToken = default);

    /// <summary>Redeems a token and returns its replacement.</summary>
    ValueTask<MotteResult<MotteRefreshTokenTicket>> RedeemAsync(
        string token,
        CancellationToken cancellationToken = default);

    /// <summary>Revokes one token, such as on sign-out.</summary>
    ValueTask<MotteResult> RevokeAsync(string token, string reason, CancellationToken cancellationToken = default);

    /// <summary>Revokes every outstanding token for an account.</summary>
    ValueTask<MotteResult> RevokeAllAsync(long userId, string reason, CancellationToken cancellationToken = default);
}
