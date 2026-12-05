using Atrium.Data;

namespace Atrium.QuickSql;

/// <summary>
/// Reads and writes an entity without the call site naming its key type.
/// </summary>
/// <typeparam name="TEntity">The entity type.</typeparam>
/// <remarks>
/// Registered side by side with <see cref="IRepository{TEntity,TKey}"/> for the same implementation, so an
/// application service can inject the shorter form and still reach the keyed members by switching contract.
/// The deliberate difference from ABP is that this shape has no members that would box a key: see
/// <see cref="IBasicRepository{TEntity}"/>.
/// </remarks>
public interface IRepository<TEntity> : IReadOnlyRepository<TEntity>, IBasicRepository<TEntity>
    where TEntity : class, IEntity
{
}
