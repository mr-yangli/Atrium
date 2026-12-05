using Microsoft.Extensions.Options;
using QuickSql;
using Atrium.QuickSql;

namespace Atrium.Idempotency.QuickSql;

/// <summary>Deletes idempotency records once their key has expired for the configured grace period.</summary>
/// <remarks>
/// An expired key is free to be claimed again, so its record no longer protects anything: it only holds
/// the response that would have been replayed. The record is found by key first, because QuickSql deletes
/// by predicate alone and an unbounded delete of a table nobody pruned would hold one lock for its length.
/// </remarks>
public sealed class AtriumIdempotencyRetentionParticipant(IOptions<AtriumRetentionOptions> options)
    : IAtriumRetentionParticipant
{
    /// <inheritdoc />
    public string Name => "idempotency-records";

    /// <inheritdoc />
    public async ValueTask<int> PurgeAsync(
        IAtriumCrossTenantSession session,
        DateTime utcNow,
        int batchSize,
        CancellationToken cancellationToken)
    {
        // Null is the switch: an operator who wants these rows kept keeps them, without also turning off
        // the refresh-token and audit sweeps that share the schedule.
        if (options.Value.IdempotencyGracePeriod is not { } gracePeriod)
        {
            return 0;
        }

        var cutoff = utcNow - gracePeriod;
        var orm = session.Orm;

        // Completed rows only. An in-progress record holds a live lease, and its ExpiresAt is the deadline of
        // that lease, which a slow request passes without finishing: deleting the row would let a concurrent
        // duplicate run the operation a second time and leave the original unable to store its response.
        var keys = await orm.Select<AtriumIdempotencyRecord>()
            .Where(record => record.Status == AtriumIdempotencyRecord.Completed && record.ExpiresAt < cutoff)
            .OrderBy(record => record.ExpiresAt)
            .Take(batchSize)
            .Select(record => record.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (keys.Count == 0)
        {
            return 0;
        }

        // The cutoff is repeated on the delete. A key selected into this batch may have been claimed again
        // by a request that arrived since, and deleting that record would let the operation run twice.
        return await orm.Delete<AtriumIdempotencyRecord>()
            .Where(record => keys.Contains(record.Id)
                && record.Status == AtriumIdempotencyRecord.Completed
                && record.ExpiresAt < cutoff)
            .ExecuteAffrowsAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
