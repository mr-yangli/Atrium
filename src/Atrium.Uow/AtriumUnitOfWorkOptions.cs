using System.Data;
using Atrium.Modularity;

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

    /// <summary>Gets or sets the isolation level requested for a transactional unit of work.</summary>
    public IsolationLevel IsolationLevel { get; set; } = IsolationLevel.ReadCommitted;
}
