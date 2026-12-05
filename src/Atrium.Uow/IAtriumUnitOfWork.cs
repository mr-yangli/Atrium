namespace Atrium.Uow;

/// <summary>An explicit unit of work boundary.</summary>
/// <remarks>
/// Opening the boundary is a synchronous step so a store can pin its transaction before any statement runs;
/// use <see cref="IAtriumUnitOfWorkManager.BeginAsync"/> to open one without suspending the caller.
/// Completion is async, and an undisposed unit of work rolls back instead of silently committing.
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
