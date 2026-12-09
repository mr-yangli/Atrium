using System.Linq.Expressions;
using QuickSql;
using QuickSql.Query;
using Motte.Uow;
using Motte.Data;

namespace Motte.QuickSql;

/// <summary>
/// The default repository over one entity of a session, on the tracked read and write paths.
/// </summary>
/// <typeparam name="TDbContext">The session that declares the entity.</typeparam>
/// <typeparam name="TEntity">The entity type.</typeparam>
/// <typeparam name="TKey">The entity's key type.</typeparam>
/// <remarks>
/// <para>
/// Everything runs through the session's tracked set rather than raw statements, which is what keeps the
/// framework's own guarantees intact on every call: the mandatory tenant filter, soft-deletable entities whose
/// delete the ORM rewrites into an update, audit stamping (creator, modifier, timestamps), optimistic
/// concurrency, and the entity-change rows the audit trail is built from. A repository writing with raw
/// inserts would be marginally cheaper and silently invisible to the audit side.
/// </para>
/// <para>
/// A unit of work changes only when a write becomes durable: with one open, <c>autoSave: false</c> leaves the
/// change pending so it commits together with the rest of the use case; with none, every write saves
/// immediately, because nothing else would.
/// </para>
/// <para>
/// Open rather than sealed so a module can give one aggregate extra members — a search, a domain-specific
/// update — by deriving from it and registering the derived type. The registration rule still favors an
/// explicit line over the published default, so that subclass is what resolves.
/// </para>
/// </remarks>
public class MotteRepository<TDbContext, TEntity, TKey>(
    TDbContext db,
    IMotteUnitOfWorkManager unitOfWorkManager)
    : IRepository<TEntity, TKey>, IRepository<TEntity>
    where TDbContext : MotteDbContext
    where TEntity : class, IEntity<TKey>
{
    /// <inheritdoc />
    public async ValueTask<TEntity> GetAsync(
        TKey key,
        CancellationToken cancellationToken = default)
        => await FindAsync(key, cancellationToken).ConfigureAwait(false)
            ?? throw new MotteEntityNotFoundException(typeof(TEntity).Name, key);

    /// <inheritdoc />
    public async ValueTask<TEntity?> FindAsync(
        TKey key,
        CancellationToken cancellationToken = default)
        => await Set().FindAsync(cancellationToken, key).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<TEntity>> GetListAsync(
        Expression<Func<TEntity, bool>>? predicate = null,
        string? sorting = null,
        CancellationToken cancellationToken = default)
        => await Apply(Set(), predicate, sorting).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<PagedResult<TEntity>> GetPagedListAsync(
        int skipCount,
        int maxResultCount,
        Expression<Func<TEntity, bool>>? predicate = null,
        string? sorting = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(skipCount, 0);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxResultCount, 1);

        // Count and slice separately rather than through the store's page-addressed helper: this surface takes
        // a skip count, and a skip that is not a multiple of the page size would otherwise report a page number
        // nobody asked for.
        var total = await Apply(Set(), predicate, null).CountAsync(cancellationToken).ConfigureAwait(false);
        var items = await Apply(Set(), predicate, sorting)
            .Skip(skipCount)
            .Take(maxResultCount)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new PagedResult<TEntity>
        {
            Items = items,
            Page = skipCount / maxResultCount + 1,
            Size = maxResultCount,
            Total = total,
            HasNext = (long)skipCount + items.Count < total,
        };
    }

    /// <inheritdoc />
    public async ValueTask<int> CountAsync(
        Expression<Func<TEntity, bool>>? predicate = null,
        CancellationToken cancellationToken = default)
        => await Apply(Set(), predicate, null).CountAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<bool> AnyAsync(
        Expression<Func<TEntity, bool>>? predicate = null,
        CancellationToken cancellationToken = default)
        => await Apply(Set(), predicate, null).AnyAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public IQuery<TEntity> Query() => Set();

    /// <inheritdoc />
    public async ValueTask<TEntity> InsertAsync(
        TEntity entity,
        bool autoSave = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        Enlist();
        Set().Add(entity);
        await SaveAsync(autoSave, cancellationToken).ConfigureAwait(false);
        return entity;
    }

    /// <inheritdoc />
    public async ValueTask InsertManyAsync(
        IEnumerable<TEntity> entities,
        bool autoSave = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entities);
        Enlist();
        Set().AddRange(entities);
        await SaveAsync(autoSave, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<TEntity> UpdateAsync(
        TEntity entity,
        bool autoSave = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);

        // Touching the entry first is what refuses an instance the session never saw. QuickSql names the
        // entity, the key, and the remedy there, so the repository adds no message of its own: an update
        // allowed to reach the tracked path with a detached instance would either write nothing or duplicate
        // a row where the caller meant an edit, and both are worse than this exception.
        Set().Entry(entity);
        Enlist();

        // Deliberately no Set().Update(entity): that marks *every* column dirty, so a caller holding a row
        // read before another scope changed a different column would write that other column back to its
        // stale value, and nothing stops it — the WHERE carries the key and the filters, and a row without a
        // declared concurrency token has no value to compare. Saving on the snapshot instead writes only the
        // columns this caller actually changed, which is also what MotteDbContext promises the audit change
        // rows: one entry per changed column rather than a whole-row dump per call.
        await SaveAsync(autoSave, cancellationToken).ConfigureAwait(false);
        return entity;
    }

    /// <inheritdoc />
    public async ValueTask DeleteAsync(
        TKey key,
        bool autoSave = false,
        CancellationToken cancellationToken = default)
        => await DeleteAsync(
            await GetAsync(key, cancellationToken).ConfigureAwait(false),
            autoSave,
            cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask DeleteAsync(
        TEntity entity,
        bool autoSave = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        // Same guard as an update: an instance this session never saw cannot be removed by it, and a delete
        // that quietly did nothing leaves data behind that the caller believes is gone.
        Set().Entry(entity);
        Enlist();
        Set().Remove(entity);
        await SaveAsync(autoSave, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DeleteManyAsync(
        IEnumerable<TEntity> entities,
        bool autoSave = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entities);
        Enlist();
        var set = Set();
        foreach (var entity in entities)
        {
            Set().Entry(entity);
            set.Remove(entity);
        }

        await SaveAsync(autoSave, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DeleteManyAsync(
        IEnumerable<TKey> keys,
        bool autoSave = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        Enlist();
        var set = Set();
        foreach (var key in keys)
        {
            var entity = await GetAsync(key, cancellationToken).ConfigureAwait(false);
            set.Remove(entity);
        }

        await SaveAsync(autoSave, cancellationToken).ConfigureAwait(false);
    }

    DbSet<TEntity> Set() => db.Set<TEntity>();

    /// <summary>
    /// Enlists the session in the open unit of work, so a write that did not ask to save now still becomes
    /// durable when that unit of work commits. Without it the participant pass never sees the session, and a
    /// pending change would be dropped at the point the caller least expects it.
    /// </summary>
    void Enlist() => unitOfWorkManager.Current?.Enlist(db);

    static IQuery<TEntity> Apply(
        IQuery<TEntity> query,
        Expression<Func<TEntity, bool>>? predicate,
        string? sorting)
    {
        if (predicate is not null)
        {
            query = query.Where(predicate);
        }

        return string.IsNullOrWhiteSpace(sorting) ? query : query.OrderBy(sorting);
    }

    async Task SaveAsync(bool autoSave, CancellationToken cancellationToken)
    {
        if (autoSave || unitOfWorkManager.Current is null)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
