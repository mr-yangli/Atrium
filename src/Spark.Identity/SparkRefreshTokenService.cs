using Microsoft.Extensions.Options;
using Spark.Id;
using Spark.Results;

namespace Spark.Identity;

/// <summary>A redeemed or issued refresh token.</summary>
/// <param name="UserId">Owner of the token.</param>
/// <param name="Token">Opaque value to return to the client; only its digest is stored.</param>
/// <param name="FamilyId">Rotation lineage, shared by every token in one chain.</param>
/// <param name="ExpiresAtUtc">Absolute expiry.</param>
public readonly record struct SparkRefreshTokenTicket(
    long UserId,
    string Token,
    string FamilyId,
    DateTime ExpiresAtUtc);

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
public interface ISparkRefreshTokenService
{
    /// <summary>Issues a token for an account in the ambient tenant.</summary>
    ValueTask<SparkResult<SparkRefreshTokenTicket>> IssueAsync(
        long userId,
        CancellationToken cancellationToken = default);

    /// <summary>Redeems a token and returns its replacement.</summary>
    ValueTask<SparkResult<SparkRefreshTokenTicket>> RedeemAsync(
        string token,
        CancellationToken cancellationToken = default);

    /// <summary>Revokes one token, such as on sign-out.</summary>
    ValueTask<SparkResult> RevokeAsync(string token, string reason, CancellationToken cancellationToken = default);

    /// <summary>Revokes every outstanding token for an account.</summary>
    ValueTask<SparkResult> RevokeAllAsync(long userId, string reason, CancellationToken cancellationToken = default);
}

/// <inheritdoc />
public sealed class SparkRefreshTokenService(
    SparkIdentityDbContext db,
    IOptions<SparkIdentityOptions> options,
    ISparkIdGenerator ids,
    TimeProvider clock) : ISparkRefreshTokenService
{
    public async ValueTask<SparkResult<SparkRefreshTokenTicket>> IssueAsync(
        long userId,
        CancellationToken cancellationToken = default)
    {
        var user = await db.Users.Where(candidate => candidate.Id == userId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return SparkResult<SparkRefreshTokenTicket>.Failure(
                new SparkError("Identity.UserNotFound", "The account was not found in this scope."));
        }

        if (!user.IsEnabled)
        {
            return SparkResult<SparkRefreshTokenTicket>.Failure(
                new SparkError("Identity.Disabled", "This account is disabled."));
        }

        return SparkResult<SparkRefreshTokenTicket>.Success(
            await CreateAsync(user, familyId: null, replaced: null, cancellationToken).ConfigureAwait(false));
    }

    public async ValueTask<SparkResult<SparkRefreshTokenTicket>> RedeemAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var hash = SparkIdentityText.Digest(token);
        var presented = await db.RefreshTokens
            .Where(candidate => candidate.TokenHash == hash)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (presented is null)
        {
            return Failure("Identity.RefreshTokenUnknown", "The refresh token is not recognized.");
        }

        if (presented.RevokedAt is not null)
        {
            if (presented.ReplacedByHash is not null && options.Value.RevokeFamilyOnReuse)
            {
                // A replaced token being offered again is the reuse signature, not a client retry: an
                // honest client holds the successor. Kill the chain, including the attacker's row.
                await RevokeFamilyAsync(presented.FamilyId, "reuse-detected", cancellationToken).ConfigureAwait(false);
                return Failure("Identity.RefreshTokenReused", "The refresh token was already used.");
            }

            return Failure("Identity.RefreshTokenRevoked", "The refresh token was revoked.");
        }

        if (!presented.IsUsable(clock.GetUtcNow().UtcDateTime))
        {
            return Failure("Identity.RefreshTokenExpired", "The refresh token has expired.");
        }

        var user = await db.Users.Where(candidate => candidate.Id == presented.UserId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (user is null || !user.IsEnabled || user.SecurityStamp != presented.SecurityStamp)
        {
            // The account changed since issue; the chain must not outlive that decision.
            await RevokeAsync(presented, "account-changed", cancellationToken).ConfigureAwait(false);
            return Failure("Identity.RefreshTokenInvalid", "The refresh token is no longer valid.");
        }

        return SparkResult<SparkRefreshTokenTicket>.Success(
            await CreateAsync(user, presented.FamilyId, presented, cancellationToken).ConfigureAwait(false));
    }

    public async ValueTask<SparkResult> RevokeAsync(
        string token,
        string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var hash = SparkIdentityText.Digest(token);
        var presented = await db.RefreshTokens
            .Where(candidate => candidate.TokenHash == hash)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (presented is null)
        {
            return SparkResult.Success();
        }

        await RevokeAsync(presented, reason, cancellationToken).ConfigureAwait(false);
        return SparkResult.Success();
    }

    public async ValueTask<SparkResult> RevokeAllAsync(
        long userId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var tokens = await db.RefreshTokens
            .Where(token => token.UserId == userId && token.RevokedAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var token in tokens)
        {
            Revoke(token, reason);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return SparkResult.Success();
    }

    async ValueTask<SparkRefreshTokenTicket> CreateAsync(
        SparkUser user,
        string? familyId,
        SparkRefreshToken? replaced,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var token = SparkIdentityText.RandomToken(settings.RefreshTokenSize);
        var issuedAt = clock.GetUtcNow().UtcDateTime;
        var row = new SparkRefreshToken
        {
            Id = ids.NextId(),
            OwnerKey = SparkUser.BuildOwnerKey(user.TenantId),
            UserId = user.Id,
            TokenHash = SparkIdentityText.Digest(token),
            FamilyId = familyId ?? SparkIdentityText.RandomToken(16),
            SecurityStamp = user.SecurityStamp,
            IssuedAt = issuedAt,
            ExpiresAt = issuedAt.Add(settings.RefreshTokenLifetime),
        };

        db.RefreshTokens.Add(row);
        if (replaced is not null)
        {
            // Rotation and invalidation commit together, so a crash cannot leave two live tokens.
            Revoke(replaced, "rotated");
            replaced.ReplacedByHash = row.TokenHash;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new SparkRefreshTokenTicket(user.Id, token, row.FamilyId, row.ExpiresAt);
    }

    async ValueTask RevokeFamilyAsync(string familyId, string reason, CancellationToken cancellationToken)
    {
        var family = await db.RefreshTokens
            .Where(token => token.FamilyId == familyId && token.RevokedAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var token in family)
        {
            Revoke(token, reason);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    async ValueTask RevokeAsync(SparkRefreshToken token, string reason, CancellationToken cancellationToken)
    {
        Revoke(token, reason);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    void Revoke(SparkRefreshToken token, string reason)
    {
        if (token.RevokedAt is null)
        {
            token.RevokedAt = clock.GetUtcNow().UtcDateTime;
            token.RevokedReason = reason;
        }
    }

    static SparkResult<SparkRefreshTokenTicket> Failure(string code, string message)
        => SparkResult<SparkRefreshTokenTicket>.Failure(new SparkError(code, message));
}
