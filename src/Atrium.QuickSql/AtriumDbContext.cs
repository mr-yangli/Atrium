using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Metadata;
using Atrium.Data;
using QuickSql.Tracking;
using Atrium.Uow;

namespace Atrium.QuickSql;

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
public abstract class AtriumDbContext(QuickSqlOrm orm, IServiceProvider services)
    : DbContext(orm), IAtriumUnitOfWorkParticipant
{
    /// <summary>
    /// Applies tenant and audit conventions to every pending entity, then saves.
    /// </summary>
    /// <remarks>
    /// <see cref="DbContext.SaveChanges()"/> delegates here, so both save entry points are covered.
    /// </remarks>
    public override async Task<SaveChangesReport> SaveChangesAsync(CancellationToken ct = default)
    {
        ApplyAtriumConventions();
        var report = await base.SaveChangesAsync(ct).ConfigureAwait(false);

        // Without a unit of work there is no participant pass, so the sink persists here instead.
        if (ScopeServices.GetService<IAtriumEntityChangeSink>() is { } sink)
        {
            await sink.FlushAsync(ct).ConfigureAwait(false);
        }

        return report;
    }

    /// <summary>
    /// Stamps the pending entities. Exposed so a unit of work can apply the same rules when it drives
    /// several contexts into one commit.
    /// </summary>
    protected void ApplyAtriumConventions()
    {
        var conventions = AtriumQuickSqlConventions.Resolve(ScopeServices);
        var sink = conventions.EntityAuditSink;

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
                default:
                    continue;
            }

            // Captured after stamping, so audit columns appear in the change set alongside real edits.
            if (sink is not null)
            {
                CaptureChanges(entry, sink);
            }
        }
    }

    /// <summary>
    /// Hands the audit sink one entity's change set. Rows are written through the same scoped ORM, so an
    /// audit entry commits or rolls back with the change it describes.
    /// </summary>
    void CaptureChanges(EntityEntry entry, IAtriumEntityChangeSink sink)
    {
        var operation = entry.State switch
        {
            EntityState.Added => "inserted",
            EntityState.Deleted => "deleted",
            _ => "updated",
        };

        var contract = Orm.Schemas.Contract(entry.EntityType);
        var entityKey = DescribeKey(entry, contract);

        // Only updates produce a column diff; an insert or delete is summarized by its key, because
        // dumping every column of every row would make the audit table the largest one in the database.
        List<AtriumEntityChange>? changes = null;
        if (operation == "updated")
        {
            foreach (var member in entry.ModifiedMembers)
            {
                var property = entry.Property(member);
                (changes ??= []).Add(new AtriumEntityChange(
                    member,
                    property.OriginalValue,
                    property.CurrentValue));
            }
        }

        sink.Record(new AtriumEntityChangeSet(
            entry.EntityType,
            entry.EntityType.Name,
            entityKey,
            operation,
            changes ?? []));
    }

    string? DescribeKey(EntityEntry entry, EntityContract contract)
    {
        if (contract.PrimaryKey.Length == 0)
        {
            return null;
        }

        var parts = new string[contract.PrimaryKey.Length];
        for (var index = 0; index < contract.PrimaryKey.Length; index++)
        {
            var member = contract.PrimaryKey[index].MemberName;
            parts[index] = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{member}={entry.Property(member).CurrentValue}");
        }

        return string.Join(",", parts);
    }

    /// <summary>Gets the scope services used to read the ambient tenant, user, and options.</summary>
    protected IServiceProvider ScopeServices { get; } = services
        ?? throw new ArgumentNullException(nameof(services));

    // Explicit implementations keep the public SaveChangesAsync signature unchanged while letting a
    // unit of work drive several contexts through the same conventions and transaction.
    ValueTask IAtriumUnitOfWorkParticipant.SaveChangesAsync(CancellationToken cancellationToken)
        => new(SaveChangesAsync(cancellationToken));

    ValueTask IAtriumUnitOfWorkParticipant.RollbackAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ChangeTracker.Clear();
        return ValueTask.CompletedTask;
    }
}
