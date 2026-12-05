namespace Atrium.Uow;

/// <summary>Opens and exposes the unit of work for the current scope.</summary>
/// <remarks>
/// A scope hosts at most one unit of work for its lifetime because it maps to one store session/connection.
/// Host code that needs a second independent transaction must create a second scope.
/// </remarks>
public interface IAtriumUnitOfWorkManager
{
    /// <summary>Gets the active unit of work, or <see langword="null"/> when none has been opened.</summary>
    IAtriumUnitOfWork? Current { get; }

    /// <summary>
    /// Opens a unit of work without suspending the calling thread.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Preferred over <see cref="Begin"/> on every request and job path. A store that must establish its
    /// transaction inside a particular execution context gets that isolation here: the method body runs on
    /// its own copy of the execution context, so an ambient slot the store writes cannot travel back into
    /// the caller's frame. The QuickSql adapter used to hop to the thread pool for exactly that, parking a
    /// thread for every transactional request.
    /// </para>
    /// <para>
    /// The returned unit of work is never <see langword="null"/>. The call completes synchronously unless the
    /// store has asynchronous work to do before the boundary exists.
    /// </para>
    /// </remarks>
    /// <param name="options">Options for the boundary; defaults apply when null.</param>
    /// <param name="cancellationToken">Cancels before anything is opened.</param>
    /// <returns>The opened unit of work.</returns>
    ValueTask<IAtriumUnitOfWork> BeginAsync(
        AtriumUnitOfWorkOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens a unit of work and returns it directly, for a call site that cannot await.
    /// </summary>
    /// <remarks>
    /// Equivalent to <see cref="BeginAsync"/>: a store that opens synchronously (as the QuickSql adapter does)
    /// returns here without ever suspending, and one that does not throws rather than blocking.
    /// </remarks>
    /// <param name="options">Options for the boundary; defaults apply when null.</param>
    IAtriumUnitOfWork Begin(AtriumUnitOfWorkOptions? options = null);
}
