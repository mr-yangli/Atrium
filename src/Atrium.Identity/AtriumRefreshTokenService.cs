using Microsoft.Extensions.Options;
using QuickSql;
using Atrium.Id;
using Atrium.Results;

namespace Atrium.Identity;

/// <inheritdoc />
public sealed class AtriumRefreshTokenService(
    AtriumIdentityDbContext db,
    IOptions<AtriumIdentityOptions> options,
    IAtriumIdGenerator ids,
    TimeProvider clock) : IAtriumRefreshTokenService
{
    /// <inheritdoc />
    public async ValueTask<AtriumResult<AtriumRefreshTokenTicket>> IssueAsync(
        long userId,
        CancellationToken cancellationToken = default)
    {
        var user = await db.Users.Where(candidate => candidate.Id == userId).FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return AtriumResult<AtriumRefreshTokenTicket>.Failure(
                new AtriumError("Identity.UserNotFound", "The account was not found in this scope."));
        }

        if (!user.IsEnabled)
        {
            return AtriumResult<AtriumRefreshTokenTicket>.Failure(
                new AtriumError("Identity.Disabled", "This account is disabled."));
        }

        return AtriumResult<AtriumRefreshTokenTicket>.Success(
            await CreateAsync(user, familyId: null, replaced: null, cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async ValueTask<AtriumResult<AtriumRefreshTokenTicket>> RedeemAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var hash = AtriumIdentityText.Digest(token);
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
            return AtriumResult<AtriumRefreshTokenTicket>.Success(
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
    public async ValueTask<AtriumResult> RevokeAsync(
        string token,
        string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var hash = AtriumIdentityText.Digest(token);
        var presented = await db.RefreshTokens
            .Where(candidate => candidate.TokenHash == hash)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (presented is null)
        {
            return AtriumResult.Success();
        }

        await RevokeAsync(presented, reason, cancellationToken).ConfigureAwait(false);
        return AtriumResult.Success();
    }

    /// <inheritdoc />
    public async ValueTask<AtriumResult> RevokeAllAsync(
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
        return AtriumResult.Success();
    }

    async ValueTask<AtriumRefreshTokenTicket> CreateAsync(
        AtriumUser user,
        string? familyId,
        AtriumRefreshToken? replaced,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var token = AtriumIdentityText.RandomToken(settings.RefreshTokenSize);
        var issuedAt = clock.GetUtcNow().UtcDateTime;
        var row = new AtriumRefreshToken
        {
            Id = ids.NextId(),
            OwnerKey = AtriumUser.BuildOwnerKey(user.TenantId),
            UserId = user.Id,
            TokenHash = AtriumIdentityText.Digest(token),
            FamilyId = familyId ?? AtriumIdentityText.RandomToken(16),
            SecurityStamp = user.SecurityStamp,
            IssuedAt = issuedAt,
            ExpiresAt = issuedAt.Add(settings.RefreshTokenLifetime),
            ConcurrencyStamp = AtriumIdentityText.RandomToken(settings.PasswordSaltSize),
        };

        db.RefreshTokens.Add(row);
        if (replaced is not null)
        {
            // Rotation and invalidation commit together, so a crash cannot leave two live tokens.
            Revoke(replaced, "rotated");
            replaced.ReplacedByHash = row.TokenHash;
            replaced.ConcurrencyStamp = AtriumIdentityText.RandomToken(settings.PasswordSaltSize);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new AtriumRefreshTokenTicket(user.Id, token, row.FamilyId, row.ExpiresAt);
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

    async ValueTask RevokeAsync(AtriumRefreshToken token, string reason, CancellationToken cancellationToken)
    {
        Revoke(token, reason);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    void Revoke(AtriumRefreshToken token, string reason)
    {
        if (token.RevokedAt is null)
        {
            token.RevokedAt = clock.GetUtcNow().UtcDateTime;
            token.RevokedReason = reason;
            token.ConcurrencyStamp = AtriumIdentityText.RandomToken(options.Value.PasswordSaltSize);
        }
    }

    static AtriumResult<AtriumRefreshTokenTicket> Failure(string code, string message)
        => AtriumResult<AtriumRefreshTokenTicket>.Failure(new AtriumError(code, message));
}
