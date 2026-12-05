namespace Atrium.Data;

/// <summary>
/// An entity with a single primary key of a known type.
/// </summary>
/// <typeparam name="TKey">The declared key type, which the repository surface carries rather than boxing.</typeparam>
/// <remarks>
/// <para>
/// Declaring the key type on the entity is what lets <c>IRepository&lt;TEntity, TKey&gt;</c> take a typed key:
/// a repository that accepted <c>object</c> would compare boxed <c>long</c> and <c>int</c> keys as different
/// values, and would hand the ORM a boxed parameter whose type no longer matches the column.
/// </para>
/// <para>
/// The setter is present because persistence fills the identifier after an insert in some paths (a generated
/// key, or a provider-side default), and the change-tracking surface needs to write it back. Application code
/// that assigns identifiers itself — the QuickId snowflake case in this framework — is free to do so before the
/// insert; the contract does not decide who assigns it.
/// </para>
/// </remarks>
public interface IEntity<TKey> : IEntity
{
    /// <summary>Gets or sets the primary key.</summary>
    TKey Id { get; set; }
}
