namespace Atrium.Data;

/// <summary>
/// Marks a type as an entity a repository can serve, without naming its key.
/// </summary>
/// <remarks>
/// The key-free <c>IRepository&lt;TEntity&gt;</c> shape is written against this marker. Entities normally
/// declare <see cref="IEntity{TKey}"/>, which derives from it; implementing only this interface is how a type
/// says "I am an entity" while keeping its identifier out of the repository surface (a composite-keyed table,
/// or one whose key is not a single column an application should be guessing at).
/// </remarks>
public interface IEntity
{
}
