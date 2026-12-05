namespace Atrium.QuickSql;
using Atrium.Data;

/// <summary>
/// Writes one entity type, without reading it back.
/// </summary>
/// <typeparam name="TEntity">The entity type.</typeparam>
/// <typeparam name="TKey">The key type, from <see cref="Data.IEntity{TKey}"/>.</typeparam>
/// <remarks>
/// <para>
/// <c>autoSave</c> carries ABP's meaning, and it matters here specifically: when a unit of work is open, a
/// false value leaves the write pending so it commits together with everything else the use case enlisted —
/// the audit rows describing the change among them, which is the property the design asks for (§9). Passing
/// true commits now, and the caller accepts that a later failure in the same use case will not undo it.
/// </para>
/// <para>
/// With no unit of work open, every write saves on its own; there is no silent batching that the caller cannot
/// see the end of.
/// </para>
/// </remarks>
public interface IBasicRepository<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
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

    /// <summary>
    /// Updates an existing entity, refusing an instance the session is not tracking: a repository is not an
    /// upsert, and an accidental insert from a detached instance is how a row gets duplicated.
    /// </summary>
    /// <param name="entity">A tracked instance with its changes applied.</param>
    /// <param name="autoSave">Whether to persist now.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    ValueTask<TEntity> UpdateAsync(
        TEntity entity,
        bool autoSave = false,
        CancellationToken cancellationToken = default);

    /// <summary>Removes a row by key, or marks it deleted when the entity is soft-deletable.</summary>
    /// <param name="key">The primary key.</param>
    /// <param name="autoSave">Whether to persist now.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    ValueTask DeleteAsync(
        TKey key,
        bool autoSave = false,
        CancellationToken cancellationToken = default);

    /// <summary>Removes a tracked instance, or marks it deleted when the entity is soft-deletable.</summary>
    /// <param name="entity">The instance to remove.</param>
    /// <param name="autoSave">Whether to persist now.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    ValueTask DeleteAsync(
        TEntity entity,
        bool autoSave = false,
        CancellationToken cancellationToken = default);

    /// <summary>Removes several rows by key as one save.</summary>
    /// <param name="keys">The primary keys.</param>
    /// <param name="autoSave">Whether to persist now.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    ValueTask DeleteManyAsync(
        IEnumerable<TKey> keys,
        bool autoSave = false,
        CancellationToken cancellationToken = default);
}
