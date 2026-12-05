using Atrium.Data;

namespace Atrium.QuickSql;

/// <summary>
/// Writes an entity without naming its key type at the call site; deletes and updates take instances.
/// </summary>
/// <typeparam name="TEntity">The entity type.</typeparam>
/// <remarks>
/// A key-free shape that accepted <c>object</c> keys would compare boxed numbers and hand the ORM a parameter
/// of the wrong type, so this contract only exposes operations an instance can express. The keyed form is
/// <see cref="IBasicRepository{TEntity,TKey}"/>.
/// </remarks>
public interface IBasicRepository<TEntity>
    where TEntity : class, IEntity
{
    /// <summary>Inserts one entity.</summary>
    /// <param name="entity">The instance to store.</param>
    /// <param name="autoSave">Whether to persist now rather than at the end of the unit of work.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    ValueTask<TEntity> InsertAsync(
        TEntity entity,
        bool autoSave = false,
        CancellationToken cancellationToken = default);

    /// <summary>Inserts a set of entities as one save.</summary>
    /// <param name="entities">The instances to store.</param>
    /// <param name="autoSave">Whether to persist now.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    ValueTask InsertManyAsync(
        IEnumerable<TEntity> entities,
        bool autoSave = false,
        CancellationToken cancellationToken = default);

    /// <summary>Updates a tracked instance.</summary>
    /// <param name="entity">An instance this session loaded or attached.</param>
    /// <param name="autoSave">Whether to persist now.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    ValueTask<TEntity> UpdateAsync(
        TEntity entity,
        bool autoSave = false,
        CancellationToken cancellationToken = default);

    /// <summary>Removes an instance, or marks it deleted when the entity is soft-deletable.</summary>
    /// <param name="entity">The instance to remove.</param>
    /// <param name="autoSave">Whether to persist now.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    ValueTask DeleteAsync(
        TEntity entity,
        bool autoSave = false,
        CancellationToken cancellationToken = default);

    /// <summary>Removes several instances as one save.</summary>
    /// <param name="entities">The instances to remove.</param>
    /// <param name="autoSave">Whether to persist now.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    ValueTask DeleteManyAsync(
        IEnumerable<TEntity> entities,
        bool autoSave = false,
        CancellationToken cancellationToken = default);
}
