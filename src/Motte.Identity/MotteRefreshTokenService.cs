using Microsoft.Extensions.Options;
using QuickSql;
using Motte.Id;
using Motte.Results;

namespace Motte.Identity;

/// <inheritdoc />
public sealed class MotteRefreshTokenService(
    MotteIdentityDbContext db,
    IOptions<MotteIdentityOptions> options,
    IMotteIdGenerator ids,
    TimeProvider clock) : IMotteRefreshTokenService
{
    /// <inheritdoc />
    public async ValueTask<MotteResult<MotteRefreshTokenTicket>> IssueAsync(
        long userId,
        CancellationToken cancellationToken = default)
    {
        var user = await db.Users.Where(candidate => candidate.Id == userId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return MotteResult<MotteRefreshTokenTicket>.Failure(
                new MotteError("Identity.UserNotFound", "The account was not found in this scope."));
        }

        if (!user.IsEnabled)
        {
            return MotteResult<MotteRefreshTokenTicket>.Failure(
                new MotteError("Identity.Disabled", "This account is disabled."));
        }

        return MotteResult<MotteRefreshTokenTicket>.Success(
            await CreateAsync(user, familyId: null, replaced: null, cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async ValueTask<MotteResult<MotteRefreshTokenTicket>> RedeemAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var hash = MotteIdentityText.Digest(token);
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

        try
        {
            return MotteResult<MotteRefreshTokenTicket>.Success(
                await CreateAsync(user, presented.FamilyId, presented, cancellationToken).ConfigureAwait(false));
        }
        catch (DbUpdateConcurrencyException)
        {
            // The presented row changed between the read and the rotation save, which for this table means
            // another redeem got there first. The save is atomic, so no successor of ours committed: the
            // winner owns the only live token. The family is deliberately not revoked here — a duplicate
            // submit is not evidence of theft, and revoking would end the session the winner just made.
            // A token replayed after its rotation completed is still caught by the reuse branch above.
            return Failure("Identity.RefreshTokenReused", "The refresh token was already used.");
        }
    }

    /// <inheritdoc />
    public async ValueTask<MotteResult> RevokeAsync(
        string token,
        string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var hash = MotteIdentityText.Digest(token);
        var presented = await db.RefreshTokens
            .Where(candidate => candidate.TokenHash == hash)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (presented is null)
        {
            return MotteResult.Success();
        }

        await RevokeAsync(presented, reason, cancellationToken).ConfigureAwait(false);
        return MotteResult.Success();
    }

    /// <inheritdoc />
    public async ValueTask<MotteResult> RevokeAllAsync(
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
        return MotteResult.Success();
    }

    async ValueTask<MotteRefreshTokenTicket> CreateAsync(
        MotteUser user,
        string? familyId,
        MotteRefreshToken? replaced,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var token = MotteIdentityText.RandomToken(settings.RefreshTokenSize);
        var issuedAt = clock.GetUtcNow().UtcDateTime;
        var row = new MotteRefreshToken
        {
            Id = ids.NextId(),
            OwnerKey = MotteUser.BuildOwnerKey(user.TenantId),
            UserId = user.Id,
            TokenHash = MotteIdentityText.Digest(token),
            FamilyId = familyId ?? MotteIdentityText.RandomToken(16),
            SecurityStamp = user.SecurityStamp,
            IssuedAt = issuedAt,
            ExpiresAt = issuedAt.Add(settings.RefreshTokenLifetime),
            ConcurrencyStamp = MotteIdentityText.RandomToken(settings.PasswordSaltSize),
        };

        db.RefreshTokens.Add(row);
        if (replaced is not null)
        {
            // Rotation and invalidation commit together, so a crash cannot leave two live tokens.
            Revoke(replaced, "rotated");
            replaced.ReplacedByHash = row.TokenHash;
            replaced.ConcurrencyStamp = MotteIdentityText.RandomToken(settings.PasswordSaltSize);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new MotteRefreshTokenTicket(user.Id, token, row.FamilyId, row.ExpiresAt);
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

    async ValueTask RevokeAsync(MotteRefreshToken token, string reason, CancellationToken cancellationToken)
    {
        Revoke(token, reason);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    void Revoke(MotteRefreshToken token, string reason)
    {
        if (token.RevokedAt is null)
        {
            token.RevokedAt = clock.GetUtcNow().UtcDateTime;
            token.RevokedReason = reason;
            token.ConcurrencyStamp = MotteIdentityText.RandomToken(options.Value.PasswordSaltSize);
        }
    }

    static MotteResult<MotteRefreshTokenTicket> Failure(string code, string message)
        => MotteResult<MotteRefreshTokenTicket>.Failure(new MotteError(code, message));
}
