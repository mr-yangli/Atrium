using QuickSql;
using QuickSql.Tracking;
using Spark.Uow;

namespace Spark.QuickSql;

/// <summary>
/// Base class for module database contexts, so tracked writes get the same guarantees as chained ones.
/// </summary>
/// <remarks>
/// <para>
/// <c>SaveChanges</c> builds its <c>SET</c> list from dirty detection, and global filters do not apply to
/// it at all. Stamping audit columns and checking the tenant here, before the base save, is what makes a
/// tracked update write those columns instead of silently dropping them.
/// </para>
/// <para>
/// Derive one context per module and register it as scoped. A context shares the scoped
/// <see cref="QuickSqlOrm"/> with the rest of the request, so it must not be cached across scopes.
/// </para>
/// </remarks>
public abstract class SparkDbContext(QuickSqlOrm orm, IServiceProvider services)
    : DbContext(orm), ISparkUnitOfWorkParticipant
{
    /// <summary>
    /// Applies tenant and audit conventions to every pending entity, then saves.
    /// </summary>
    /// <remarks>
    /// <see cref="DbContext.SaveChanges()"/> delegates here, so both save entry points are covered.
    /// </remarks>
    public override Task<SaveChangesReport> SaveChangesAsync(CancellationToken ct = default)
    {
        ApplySparkConventions();
        return base.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Stamps the pending entities. Exposed so a unit of work can apply the same rules when it drives
    /// several contexts into one commit.
    /// </summary>
    protected void ApplySparkConventions()
    {
        var conventions = SparkQuickSqlConventions.Resolve(ScopeServices);

        // Detect first: an entity whose properties changed by the caller is still Unmodified until then,
        // and the convention pass needs the real state to decide what to stamp.
        ChangeTracker.DetectChanges();
        foreach (var entry in ChangeTracker.Entries())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    conventions.StampInsert(entry.Entity);
                    break;
                case EntityState.Modified:
                    conventions.StampUpdate(entry.Entity, entry);
                    break;
                case EntityState.Deleted:
                    conventions.GuardTenant(entry.Entity, isInsert: false);
                    break;
            }
        }
    }

    /// <summary>Gets the scope services used to read the ambient tenant, user, and options.</summary>
    protected IServiceProvider ScopeServices { get; } = services
        ?? throw new ArgumentNullException(nameof(services));

    // Explicit implementations keep the public SaveChangesAsync signature unchanged while letting a
    // unit of work drive several contexts through the same conventions and transaction.
    ValueTask ISparkUnitOfWorkParticipant.SaveChangesAsync(CancellationToken cancellationToken)
        => new(SaveChangesAsync(cancellationToken));

    ValueTask ISparkUnitOfWorkParticipant.RollbackAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ChangeTracker.Clear();
        return ValueTask.CompletedTask;
    }
}
