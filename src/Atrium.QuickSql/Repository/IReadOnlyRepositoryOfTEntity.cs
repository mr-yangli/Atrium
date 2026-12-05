using System.Linq.Expressions;
using QuickSql;
using QuickSql.Query;
using Atrium.Data;

namespace Atrium.QuickSql;

/// <summary>
/// Reads an entity without naming its key type at the call site.
/// </summary>
/// <typeparam name="TEntity">The entity type.</typeparam>
/// <remarks>
/// The keyed members are missing on purpose. ABP reaches the same convenience by letting the key be
/// <c>object</c>, which after boxing makes a <c>long</c> key unequal to an <c>int</c> one and sends the ORM a
/// parameter whose type no longer matches the column. Here the shape that needs a key is simply the other
/// contract, <see cref="IRepository{TEntity,TKey}"/>, and both resolve to the same instance.
/// </remarks>
public interface IReadOnlyRepository<TEntity>
    where TEntity : class, IEntity
{
    /// <summary>Reads every match, optionally filtered and sorted.</summary>
    /// <param name="predicate">An additional filter combined with the session's own.</param>
    /// <param name="sorting">QuickSql sorting text, such as <c>"Title desc"</c>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    ValueTask<IReadOnlyList<TEntity>> GetListAsync(
        Expression<Func<TEntity, bool>>? predicate = null,
        string? sorting = null,
        CancellationToken cancellationToken = default);

    /// <summary>Reads one page with the total row count for the same filter.</summary>
    /// <param name="skipCount">Rows to skip.</param>
    /// <param name="maxResultCount">Page size, at least one.</param>
    /// <param name="predicate">An additional filter.</param>
    /// <param name="sorting">Sorting text.</param>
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

    /// <summary>A chainable query over this entity, for anything the fixed members cannot express.</summary>
    IQuery<TEntity> Query();
}
