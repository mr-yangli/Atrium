using Atrium.Data;

namespace Atrium.QuickSql;

/// <summary>
/// The path that removes a soft-deletable entity's row itself.
/// </summary>
/// <typeparam name="TEntity">The entity type.</typeparam>
/// <typeparam name="TKey">The key type, from <see cref="IEntity{TKey}"/>.</typeparam>
/// <remarks>
/// The ordinary delete marks the row deleted, which is the right default: a user action is not a data purge,
/// and the trail that outlives the row is usually what an operator needed afterwards. Hard deletion is a
/// separate contract member rather than a flag on the normal one, so a retention or erasure path is findable
/// in code by the type it asks for, and a reviewer can grep for it.
/// </remarks>
public interface IDeleteableRepository<TEntity, TKey>
    where TEntity : class, IEntity<TKey>, ISoftDelete
{
    /// <summary>Removes the row instead of setting its deleted flag.</summary>
    /// <param name="key">The primary key.</param>
    /// <param name="autoSave">Whether to persist now rather than at the end of the unit of work.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    ValueTask HardDeleteAsync(
        TKey key,
        bool autoSave = false,
        CancellationToken cancellationToken = default);
}
