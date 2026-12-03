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

/// <summary>A store participant that a unit of work drives as one logical write.</summary>
/// <remarks>
/// Implementations must not commit independently when the unit of work is transactional; they write to
/// the store's ambient transaction and let the unit of work settle it. <see cref="RollbackAsync"/> discards
/// in-memory pending state so a settled batch cannot be saved again from a stale tracker.
/// </remarks>
public interface IAtriumUnitOfWorkParticipant
{
    /// <summary>Writes pending changes without committing the unit of work's transaction.</summary>
    ValueTask SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>Discards pending in-memory changes after a rollback.</summary>
    ValueTask RollbackAsync(CancellationToken cancellationToken);
}

/// <summary>An explicit unit of work boundary.</summary>
/// <remarks>
/// Begin happens synchronously so a store can install its transaction in the caller's execution frame;
/// suspension across an async callee is not reliable. Completion is async, and an undisposed unit of work
/// rolls back instead of silently committing.
/// </remarks>
public interface IAtriumUnitOfWork : IAsyncDisposable
{
    /// <summary>Gets the options this unit of work was opened with.</summary>
    AtriumUnitOfWorkOptions Options { get; }

    /// <summary>Gets whether the transaction was committed successfully.</summary>
    bool IsCommitted { get; }

    /// <summary>Gets whether this unit of work has been committed or rolled back.</summary>
    bool IsCompleted { get; }

    /// <summary>Adds a participant to this unit of work. Enlisting the same instance twice is a no-op.</summary>
    void Enlist(IAtriumUnitOfWorkParticipant participant);

    /// <summary>Saves every enlisted participant in enlistment order without completing the unit of work.</summary>
    ValueTask SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves all participants, commits the transaction, and completes the unit of work.</summary>
    ValueTask CommitAsync(CancellationToken cancellationToken = default);

    /// <summary>Rolls back the transaction and discards every participant's pending changes.</summary>
    /// <remarks>
    /// A non-transactional unit of work has no transaction to roll back: stores may already have committed
    /// their writes, so this call only discards pending in-memory state.
    /// </remarks>
    ValueTask RollbackAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Registers work that runs inside the transaction: after every participant has saved, before commit,
    /// followed by a second save pass so writes made here commit with the unit of work.
    /// </summary>
    /// <remarks>
    /// Use this for local domain event handling, where the handler's own writes must either all persist or
    /// all disappear with the rollback. A rollback after these callbacks ran leaves no trace in the store,
    /// so anything already sent outside the database would be a lie — that belongs in
    /// <see cref="AddPostCommit"/>.
    /// </remarks>
    void AddPreCommit(Func<CancellationToken, ValueTask> callback);

    /// <summary>
    /// Registers work that runs only after the transaction committed successfully.
    /// </summary>
    /// <remarks>
    /// Failures here are reported by the implementation rather than thrown to the caller: the data is
    /// already durable, and turning a completed commit into an error invites the caller to repeat work
    /// that has happened. Handlers must therefore be idempotent or reconcilable — cache invalidation,
    /// retryable outbox pickup, or an explicit compensation path.
    /// </remarks>
    void AddPostCommit(Func<CancellationToken, ValueTask> callback);
}

/// <summary>Opens and exposes the unit of work for the current scope.</summary>
/// <remarks>
/// A scope hosts at most one unit of work for its lifetime because it maps to one store session/connection.
/// Host code that needs a second independent transaction must create a second scope.
/// </remarks>
public interface IAtriumUnitOfWorkManager
{
    /// <summary>Gets the active unit of work, or <see langword="null"/> when none has been opened.</summary>
    IAtriumUnitOfWork? Current { get; }

    /// <summary>Opens a unit of work in the caller's synchronous execution frame.</summary>
    IAtriumUnitOfWork Begin(AtriumUnitOfWorkOptions? options = null);
}

/// <summary>Registers the provider-neutral unit of work contracts.</summary>
/// <remarks>A persistence adapter (such as <c>Atrium.QuickSql</c>) supplies the manager implementation.</remarks>
public sealed class AtriumUowModule : AtriumModule;
