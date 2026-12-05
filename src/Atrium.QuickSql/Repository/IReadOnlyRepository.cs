using System.Linq.Expressions;
using QuickSql;
using QuickSql.Query;
using Atrium.Data;

namespace Atrium.QuickSql;

/// <summary>
/// Reads one entity type, with no way to change it.
/// </summary>
/// <typeparam name="TEntity">The entity type.</typeparam>
/// <typeparam name="TKey">The key type, from <see cref="Data.IEntity{TKey}"/>.</typeparam>
/// <remarks>
/// <para>
/// Modelled on ABP's read-only repository and shaped for QuickSql. Two ABP members are deliberately absent:
/// <c>GetQueryable()</c>, because QuickSql builds queries from expression chains rather than
/// <see cref="IQueryable{T}"/>, and the <c>includeDetails</c> flag, because "which navigations to load" is
/// per-query knowledge a repository cannot answer generically. <see cref="Query"/> is the equivalent escape
/// hatch: it hands over the chainable query, where <c>Load</c>/<c>Includes</c> and any projection are available.
/// </para>
/// <para>
/// Reads honor everything the scoped session enforces — the mandatory tenant filter, soft-delete filtering,
/// and any registered global filter — so a repository is not a place where isolation can be bypassed. Raw SQL
/// and provider bulk paths are the documented way to leave that boundary (§8), and a repository never does.
/// </para>
/// </remarks>
public interface IReadOnlyRepository<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
{
    /// <summary>
    /// Reads one entity by key, and fails when it is not there: the caller said "this must exist".
    /// </summary>
    /// <param name="key">The primary key.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="AtriumEntityNotFoundException">No row matched, including a tenant-filtered or soft-deleted one.</exception>
    ValueTask<TEntity> GetAsync(TKey key, CancellationToken cancellationToken = default);

    /// <summary>Reads one entity by key, or <see langword="null"/> when nothing matches.</summary>
    /// <param name="key">The primary key.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    ValueTask<TEntity?> FindAsync(TKey key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads every match, optionally filtered, in the order named by <paramref name="sorting"/>.
    /// </summary>
    /// <param name="predicate">An additional filter combined with the session's own.</param>
    /// <param name="sorting">QuickSql sorting text, such as <c>"Title desc, Id asc"</c>; null keeps the store's order.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <remarks>
    /// Unfiltered reads are unbounded on purpose: the caller is asking for a whole set, which is fine for a
    /// dictionary table and a mistake for a growing one. A bounded screen uses
    /// <see cref="GetPagedListAsync"/> or a predicate.
    /// </remarks>
    ValueTask<IReadOnlyList<TEntity>> GetListAsync(
        Expression<Func<TEntity, bool>>? predicate = null,
        string? sorting = null,
        CancellationToken cancellationToken = default);

    /// <summary>Reads one page, with the total row count for the same filter.</summary>
    /// <param name="skipCount">Rows to skip.</param>
    /// <param name="maxResultCount">Page size, at least one.</param>
    /// <param name="predicate">An additional filter.</param>
    /// <param name="sorting">Sorting text; a page without a stable order can repeat or drop rows between calls.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    ValueTask<PagedResult<TEntity>> GetPagedListAsync(
        int skipCount,
        int maxResultCount,
        Expression<Func<TEntity, bool>>? predicate = null,
        string? sorting = null,
        CancellationToken cancellationToken = default);

    /// <summary>Counts the rows the filter matches.</summary>
    /// <param name="predicate">An optional filter.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    ValueTask<int> CountAsync(
        Expression<Func<TEntity, bool>>? predicate = null,
        CancellationToken cancellationToken = default);

    /// <summary>Whether any row matches the filter.</summary>
    /// <param name="predicate">An optional filter.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    ValueTask<bool> AnyAsync(
        Expression<Func<TEntity, bool>>? predicate = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// A chainable query over this entity, for anything the fixed members above cannot express: joins,
    /// projections, navigation loading, group by, set operations.
    /// </summary>
    IQuery<TEntity> Query();
}
