using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Atrium.MultiTenancy;

namespace Atrium.QuickSql;

/// <summary>
/// Runs every registered <see cref="IAtriumRetentionParticipant"/> once, against each database in reach.
/// </summary>
/// <remarks>
/// <para>
/// One pass covers the shared database and then every tenant that has a database of its own, because
/// connection routing picks a database per tenant and an expired row does not care which one it is in.
/// Inside a database the pass is a cross-tenant session: old rows belong to every tenant and to none in
/// particular, and the session records that isolation was suspended and why.
/// </para>
/// <para>
/// A participant that fails is logged and skipped while the others still run, so one broken cleanup does
/// not leave every other table growing. Several hosts may run the pass at the same time: the deletes are
/// keyed and idempotent, and the loser of a race simply deletes nothing.
/// </para>
/// </remarks>
public sealed class AtriumRetentionRunner(
    IServiceScopeFactory scopeFactory,
    IEnumerable<IAtriumRetentionParticipant> participants,
    IOptions<AtriumRetentionOptions> options,
    TimeProvider timeProvider,
    ILogger<AtriumRetentionRunner> logger)
{
    // Materialized once: a pass creates scopes, and a lazily resolved enumerable would be asked for them
    // again from inside each of those.
    readonly IReadOnlyCollection<IAtriumRetentionParticipant> _participants = [.. participants];

    /// <summary>Purpose recorded for the cross-tenant session, and so in the log.</summary>
    public const string Purpose = "retention-cleanup";

    /// <summary>
    /// How many cleanups the pass has. Zero means no module in this host owns expiring data, and the
    /// schedule has nothing to wake up for.
    /// </summary>
    public int ParticipantCount => _participants.Count;

    /// <summary>Lease this pass claims, so replicas of one deployment take turns instead of racing.</summary>
    public const string LeaseName = "retention";

    /// <summary>Runs one cleanup pass and returns how many rows it removed.</summary>
    /// <remarks>
    /// Replicas wake together, so the pass first takes the lease: without it every instance scans and deletes
    /// the same rows, and two overlapping key-set deletes are how a cleanup ends up deadlocking a server. A
    /// host whose scheduler already guarantees one runner replaces <see cref="IAtriumRetentionGate"/> and the
    /// pass runs unguarded.
    /// </remarks>
    public async ValueTask<int> RunAsync(CancellationToken cancellationToken = default)
    {
        var registered = _participants;
        if (registered.Count == 0)
        {
            return 0;
        }

        // The gate is held for the whole pass rather than borrowed per statement: a lease released while this
        // instance is still deleting would let a second one start the same work.
        using var gateScope = scopeFactory.CreateScope();
        var gate = gateScope.ServiceProvider.GetService<IAtriumRetentionGate>();
        if (gate is null)
        {
            return await RunPassAsync(registered, cancellationToken).ConfigureAwait(false);
        }

        var permit = await gate
            .TryAcquireAsync(LeaseName, options.Value.Interval, cancellationToken)
            .ConfigureAwait(false);
        if (permit is null)
        {
            // Standing down is the intended behavior, not a failure worth an error on every interval.
            logger.LogDebug(
                "Another instance holds the {Lease} retention lease, so this pass is skipped.",
                LeaseName);
            return 0;
        }

        try
        {
            return await RunPassAsync(registered, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await gate.ReleaseAsync(permit, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception releaseFailure)
            {
                // The lease expires on its own at the end of its window, so this is a wasted interval rather
                // than a stuck schedule. It must not replace whatever the pass itself reported.
                logger.LogWarning(
                    releaseFailure,
                    "The retention lease could not be released early. It expires at the end of its window.");
            }
        }
    }

    async ValueTask<int> RunPassAsync(
        IReadOnlyCollection<IAtriumRetentionParticipant> registered,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var removed = 0;
        foreach (var target in await ResolveTargetsAsync(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Read per database rather than once per pass: a pass over every tenant's database can outlast
            // the difference between its first cutoff and its last, and a cutoff must not judge later work by
            // the age of the earliest.
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            using var scope = scopeFactory.CreateScope();
            var provider = scope.ServiceProvider;

            // The tenant is applied before the cross-tenant session creates its own scope, because that is
            // when the ORM picks its connection string.
            using var tenant = provider.GetService<ICurrentTenant>()?.Change(target);
            removed += await provider.GetRequiredService<IAtriumCrossTenantScope>()
                .RunAsync(
                    Purpose,
                    (session, token) => PurgeAsync(registered, session, utcNow, settings, token),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        return removed;
    }

    /// <summary>The shared database first, then each tenant whose rows live in a database of its own.</summary>
    async ValueTask<IReadOnlyList<TenantInfo?>> ResolveTargetsAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetService<ITenantStore>();
        if (store is null)
        {
            // Without a registry nothing is routed by tenant, so every row shares the application database.
            return [null];
        }

        List<TenantInfo?> targets = [null];
        foreach (var tenant in await store.GetListAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!tenant.IsSharedDatabase)
            {
                targets.Add(tenant);
            }
        }

        return targets;
    }

    async ValueTask<int> PurgeAsync(
        IReadOnlyCollection<IAtriumRetentionParticipant> registered,
        IAtriumCrossTenantSession session,
        DateTime utcNow,
        AtriumRetentionOptions settings,
        CancellationToken cancellationToken)
    {
        var removed = 0;
        foreach (var participant in registered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            removed += await PurgeAsync(participant, session, utcNow, settings, cancellationToken).ConfigureAwait(false);
        }

        return removed;
    }

    async ValueTask<int> PurgeAsync(
        IAtriumRetentionParticipant participant,
        IAtriumCrossTenantSession session,
        DateTime utcNow,
        AtriumRetentionOptions settings,
        CancellationToken cancellationToken)
    {
        var count = 0;
        try
        {
            for (var batch = 0; batch < settings.MaxBatchesPerRun; batch++)
            {
                var deleted = await participant
                    .PurgeAsync(session, utcNow, settings.BatchSize, cancellationToken)
                    .ConfigureAwait(false);
                count += deleted;

                // A short batch reached the end of what is expired. A full one may have more behind it,
                // which the bounded loop takes now and the next pass takes otherwise.
                if (deleted < settings.BatchSize)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "Retention cleanup of '{Participant}' failed. It is tried again on the next pass.",
                participant.Name);
        }

        if (count > 0)
        {
            logger.LogInformation("Retention cleanup removed {Count} row(s) from {Participant}.", count, participant.Name);
        }

        return count;
    }
}
