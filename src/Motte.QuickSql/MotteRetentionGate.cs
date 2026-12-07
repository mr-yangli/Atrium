using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using Motte.Conventions;

namespace Motte.QuickSql;

/// <inheritdoc />
/// <remarks>
/// The claim is a single <c>UPDATE ... WHERE Name = @name AND ExpiresAt &lt; @now</c> rather than a read
/// followed by a write, because a read-then-write is exactly the window in which two instances both decide
/// they won. Stores serialize concurrent updates to one row, so the loser re-evaluates the predicate against
/// the row the winner just moved and matches nothing. No transaction is opened around it: the statement is
/// the whole operation, and a pass that cannot claim its lease has nothing else to do.
/// </remarks>
[MotteRegisterServices(ServiceLifetime.Scoped, Services = [typeof(IMotteRetentionGate)])]
public sealed class MotteRetentionGate(QuickSqlOrm orm, TimeProvider timeProvider) : IMotteRetentionGate
{
    /// <inheritdoc />
    public async ValueTask<MotteRetentionPermit?> TryAcquireAsync(
        string name,
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        var owner = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var until = now.Add(duration);

        var taken = await orm.Update<MotteRetentionLease>()
            .Set(lease => lease.Owner, owner)
            .Set(lease => lease.ExpiresAt, until)
            .Where(lease => lease.Name == name && lease.ExpiresAt <= now)
            .ExecuteAffrowsAsync(cancellationToken)
            .ConfigureAwait(false);
        if (taken == 1)
        {
            return new MotteRetentionPermit(name, owner);
        }

        // Nothing matched: either the lease is live in the row, or this database has never run the pass and
        // the row is still missing.
        if (await orm.Select<MotteRetentionLease>()
                .Where(lease => lease.Name == name)
                .AnyAsync(cancellationToken)
                .ConfigureAwait(false))
        {
            return null;
        }

        try
        {
            await orm.Insert(new MotteRetentionLease { Name = name, Owner = owner, ExpiresAt = until })
                .ExecuteAffrowsAsync(cancellationToken)
                .ConfigureAwait(false);
            return new MotteRetentionPermit(name, owner);
        }
        catch (DbUpdateException)
        {
            // Another instance inserted first, and its lease is the live one. Reporting the pass as
            // already-running is the truth; racing it a second time would only repeat the insert.
            return null;
        }
    }

    /// <inheritdoc />
    public async ValueTask ReleaseAsync(
        MotteRetentionPermit permit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(permit);

        // Owner is part of the predicate. A pass that outlived its window was taken over by another
        // instance, and this release must not free the lease that instance is working under.
        await orm.Update<MotteRetentionLease>()
            .Set(lease => lease.ExpiresAt, timeProvider.GetUtcNow().UtcDateTime)
            .Where(lease => lease.Name == permit.Name && lease.Owner == permit.Owner)
            .ExecuteAffrowsAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
