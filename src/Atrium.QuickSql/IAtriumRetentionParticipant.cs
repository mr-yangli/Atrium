using Atrium.Conventions;
using Microsoft.Extensions.DependencyInjection;

namespace Atrium.QuickSql;

/// <summary>
/// Removes one kind of stored data once its retention has ended.
/// </summary>
/// <remarks>
/// <para>
/// A participant is found by the convention scan, so a module that owns expiring data brings its own
/// cleanup and the host writes none. Participants run on the schedule under
/// <c>Atrium:Retention</c>, in bounded batches: a table that grew for weeks is reduced over several runs
/// instead of by one long delete.
/// </para>
/// <para>
/// The session is the cross-tenant one. Expired rows belong to every tenant and to none of them in
/// particular, so tenant filtering is suspended for the run and the suspension is logged, as for any other
/// cross-tenant work. A participant therefore deletes by the cutoff it is handed and by nothing else, and
/// repeats the cutoff on the delete itself: a row selected into the batch may have been claimed again by a
/// request that arrived since.
/// </para>
/// </remarks>
[AtriumCollectionContract(ServiceLifetime.Singleton)]
public interface IAtriumRetentionParticipant
{
    /// <summary>What this participant removes, for the log.</summary>
    string Name { get; }

    /// <summary>Deletes up to <paramref name="batchSize"/> rows whose retention has ended.</summary>
    /// <returns>How many rows were deleted; a full batch means more may remain.</returns>
    ValueTask<int> PurgeAsync(
        IAtriumCrossTenantSession session,
        DateTime utcNow,
        int batchSize,
        CancellationToken cancellationToken);
}
