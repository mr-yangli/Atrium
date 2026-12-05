using System.Data;

namespace Atrium.Uow;

/// <summary>Options chosen when a unit of work is opened.</summary>
/// <remarks>
/// A non-transactional unit of work still drives its participants in one pass, but leaves each store's
/// own save behavior intact. Read-only or query endpoints can use it to avoid holding a connection open
/// longer than necessary.
/// </remarks>
public sealed class AtriumUnitOfWorkOptions
{
    /// <summary>Gets or sets whether participant writes are committed atomically. Defaults to <see langword="true"/>.</summary>
    public bool IsTransactional { get; set; } = true;

    /// <summary>
    /// Gets or sets the isolation level requested for a transactional unit of work. Defaults to
    /// <see cref="IsolationLevel.Unspecified"/>, which lets the store apply its own default.
    /// </summary>
    /// <remarks>
    /// Naming a level here is a demand, not a hint: a driver that cannot honor it refuses the transaction
    /// outright. Microsoft.Data.Sqlite accepts <c>Unspecified</c> and rejects an explicit <c>ReadCommitted</c>
    /// on its immediate-begin path, so a framework default of <c>ReadCommitted</c> would break every SQLite
    /// deployment to buy nothing on the servers that do support it. Pin a level per endpoint, or through
    /// <c>Atrium:HttpApi:IsolationLevel</c>, where the store is known.
    /// </remarks>
    public IsolationLevel IsolationLevel { get; set; } = IsolationLevel.Unspecified;
}
