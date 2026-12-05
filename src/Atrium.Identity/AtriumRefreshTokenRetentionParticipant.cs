using Microsoft.Extensions.Options;
using QuickSql;
using Atrium.QuickSql;

namespace Atrium.Identity;

/// <summary>
/// Deletes refresh tokens that stopped being usable for longer than the configured grace period.
/// </summary>
/// <remarks>
/// A token that merely expired is dead weight, but a token that was replaced is evidence: presenting it
/// again is how a stolen chain is recognized, and the service answers that by revoking the family. The
/// row is therefore kept for the grace period after it expired or was revoked, and deleted only once
/// both are past. See <see cref="AtriumRetentionOptions.RefreshTokenGracePeriod"/>.
/// </remarks>
public sealed class AtriumRefreshTokenRetentionParticipant(IOptions<AtriumRetentionOptions> options)
    : IAtriumRetentionParticipant
{
    /// <inheritdoc />
    public string Name => "refresh-tokens";

    /// <inheritdoc />
    public async ValueTask<int> PurgeAsync(
        IAtriumCrossTenantSession session,
        DateTime utcNow,
        int batchSize,
        CancellationToken cancellationToken)
    {
        if (options.Value.RefreshTokenGracePeriod is not { } gracePeriod)
        {
            return 0;
        }

        var cutoff = utcNow - gracePeriod;
        var orm = session.Orm;
        var keys = await orm.Select<AtriumRefreshToken>()
            .Where(token => token.ExpiresAt < cutoff && (token.RevokedAt == null || token.RevokedAt < cutoff))
            .OrderBy(token => token.ExpiresAt)
            .Take(batchSize)
            .Select(token => token.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (keys.Count == 0)
        {
            return 0;
        }

        // The conditions are repeated on the delete. A token that expired long ago and is revoked a moment
        // ago, by a sign-out-everywhere that touches only live rows, is evidence from that moment and is
        // kept for its grace period rather than deleted as the expired row it was selected as.
        return await orm.Delete<AtriumRefreshToken>()
            .Where(token => keys.Contains(token.Id)
                && token.ExpiresAt < cutoff
                && (token.RevokedAt == null || token.RevokedAt < cutoff))
            .ExecuteAffrowsAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
