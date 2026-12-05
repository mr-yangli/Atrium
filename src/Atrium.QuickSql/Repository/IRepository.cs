namespace Atrium.QuickSql;
using Atrium.Data;

/// <summary>
/// Reads and writes one entity type, registered by default for every entity a session declares.
/// </summary>
/// <typeparam name="TEntity">The entity type.</typeparam>
/// <typeparam name="TKey">The key type, from <see cref="Data.IEntity{TKey}"/>.</typeparam>
/// <remarks>
/// ABP's shape, kept on purpose: an application service injects <c>IRepository&lt;Order, long&gt;</c> and stays
/// out of the session, so the use case is testable against an in-memory implementation and the persistence
/// choice stays in one place. The session stays injectable directly — the module's own
/// <c>AtriumDbContext</c> subclass — for the cases where a repository is the wrong abstraction: a large
/// set-based update, or a multi-entity statement a repository would only be able to fake.
/// </remarks>
public interface IRepository<TEntity, TKey> : IReadOnlyRepository<TEntity, TKey>, IBasicRepository<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
{
}
