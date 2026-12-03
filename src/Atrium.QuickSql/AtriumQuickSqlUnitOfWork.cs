using System.Data;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
using System.Threading;
using QuickSql;
using QuickSql.Transactions;
using Atrium.Uow;

namespace Atrium.QuickSql;

/// <summary>
/// Scoped manager that pins one transaction to the scoped QuickSql ORM for the lifetime of a unit of work.
/// </summary>
/// <remarks>
/// <c>BeginSessionTransaction</c> is deliberate: an application frame opens the unit of work, but the
/// statements execute in deeper async frames where an ambient <see cref="AsyncLocal{T}"/> write would no
/// longer be visible. Pinning to the scoped ORM makes every participating context join the same
/// transaction, because QuickSql's <c>SaveChanges</c> resolves the transaction from that ORM.
/// </remarks>
internal sealed class AtriumQuickSqlUnitOfWorkManager(
    QuickSqlOrm orm,
    ILogger<AtriumQuickSqlUnitOfWork>? logger) : IAtriumUnitOfWorkManager
{
    AtriumQuickSqlUnitOfWork? _current;
    bool _begun;

    /// <inheritdoc />
    public IAtriumUnitOfWork? Current => _current;

    /// <inheritdoc />
    public IAtriumUnitOfWork Begin(AtriumUnitOfWorkOptions? options = null)
    {
        // One unit of work per scope, for the scope's whole lifetime. Reusing a scope would leave a
        // completed QuickSql transaction in the caller's ambient AsyncLocal frame, which SaveChanges
        // could join by mistake. A second transaction needs a fresh scope and flow.
        if (_begun)
        {
            throw new InvalidOperationException(
                "This scope has already hosted a unit of work. Create a new scope for an independent transaction.");
        }

        options ??= new AtriumUnitOfWorkOptions();
        _begun = true;

        // QuickSql installs an ambient AsyncLocal slot when it begins a transaction. That slot cannot be
        // cleared from a later async frame (Commit/Rollback), so it would outlive a completed unit of work
        // in the caller's flow and make later ORM calls join a finished transaction. Suppress flow here:
        // the session pin on the ORM is what SaveChanges actually resolves, and it is unbound on finish.
        var transaction = options.IsTransactional
            ? BeginWithoutAmbientFlow(options.IsolationLevel)
            : null;

        _current = new AtriumQuickSqlUnitOfWork(options, transaction, OnCompleted, LogPostCommitFailure);
        return _current;
    }

    IQuickSqlTransaction BeginWithoutAmbientFlow(IsolationLevel isolationLevel)
    {
        using (ExecutionContext.SuppressFlow())
        {
            return orm.BeginSessionTransaction(isolationLevel);
        }
    }

    void LogPostCommitFailure(Exception exception)
    {
        // A host without a logging pipeline must still hear about it: the commit already landed, so
        // dropping the failure would hide work that needs retry or reconciliation.
        if (logger is null)
        {
            ExceptionDispatchInfo.Capture(exception).Throw();
        }

        logger.LogError(
            exception,
            "A post-commit callback failed after the unit of work committed. " +
            "The data is durable, so this work needs retry or reconciliation.");
    }

    void OnCompleted(AtriumQuickSqlUnitOfWork unitOfWork)
    {
        if (ReferenceEquals(_current, unitOfWork))
        {
            _current = null;
        }
    }
}

/// <summary>Drives enlisted Atrium contexts into one QuickSql transaction.</summary>
internal sealed class AtriumQuickSqlUnitOfWork(
    AtriumUnitOfWorkOptions options,
    IQuickSqlTransaction? transaction,
    Action<AtriumQuickSqlUnitOfWork> onCompleted,
    Action<Exception> onPostCommitFailure) : IAtriumUnitOfWork
{
    readonly List<IAtriumUnitOfWorkParticipant> _participants = [];
    readonly List<Func<CancellationToken, ValueTask>> _preCommit = [];
    readonly List<Func<CancellationToken, ValueTask>> _postCommit = [];

    /// <inheritdoc />
    public AtriumUnitOfWorkOptions Options { get; } = options;

    /// <inheritdoc />
    public bool IsCommitted { get; private set; }

    /// <inheritdoc />
    public bool IsCompleted { get; private set; }

    /// <inheritdoc />
    public void Enlist(IAtriumUnitOfWorkParticipant participant)
    {
        ArgumentNullException.ThrowIfNull(participant);
        if (IsCompleted)
        {
            throw new InvalidOperationException("Cannot enlist a participant in a completed unit of work.");
        }

        foreach (var existing in _participants)
        {
            // A participant can be enlisted by several application services in one use case.
            if (ReferenceEquals(existing, participant))
            {
                return;
            }
        }

        _participants.Add(participant);
    }

    /// <inheritdoc />
    public async ValueTask SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfCompleted();

        // Index-based rather than a snapshot: a participant can enlist another while saving (an audit writer
        // joins when it first sees a change), and that late participant still has to be saved in this pass.
        for (var index = 0; index < _participants.Count; index++)
        {
            await _participants[index].SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask CommitAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfCompleted();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            // Pre-commit work can write, so participants save a second time inside the same transaction.
            // Without any callback there is nothing new to flush, and re-running a participant's save would
            // replay one-shot work such as an idempotency completion.
            if (_preCommit.Count > 0)
            {
                foreach (var callback in _preCommit)
                {
                    await callback(cancellationToken).ConfigureAwait(false);
                }

                await SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            transaction?.Commit();
            IsCommitted = true;
        }
        catch
        {
            // A failed save leaves earlier participants' trackers holding rows that were never committed.
            // Clear them as part of rollback, but never let cleanup hide the original failure.
            try
            {
                await RollbackCoreAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
            }

            throw;
        }
        finally
        {
            Complete();
        }

        if (!IsCommitted)
        {
            return;
        }

        // The commit is already durable: a callback failure is reported, never turned back into an error
        // that would invite the caller to repeat work that has happened.
        foreach (var callback in _postCommit)
        {
            try
            {
                await callback(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                onPostCommitFailure(exception);
            }
        }
    }

    /// <inheritdoc />
    public void AddPreCommit(Func<CancellationToken, ValueTask> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ThrowIfCompleted();
        _preCommit.Add(callback);
    }

    /// <inheritdoc />
    public void AddPostCommit(Func<CancellationToken, ValueTask> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ThrowIfCompleted();
        _postCommit.Add(callback);
    }

    /// <inheritdoc />
    public async ValueTask RollbackAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsCompleted)
        {
            return;
        }

        await RollbackCoreAsync(cancellationToken).ConfigureAwait(false);
    }

    async ValueTask RollbackCoreAsync(CancellationToken cancellationToken)
    {
        Exception? failure = null;
        try
        {
            transaction?.Rollback();
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            Complete();
        }

        foreach (var participant in _participants)
        {
            await participant.RollbackAsync(cancellationToken).ConfigureAwait(false);
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (IsCompleted)
        {
            return;
        }

        // No Commit means rollback. CancellationToken.None because cleanup must still run when the work
        // was cancelled; a cleanup failure must not replace an exception already in flight.
        try
        {
            await RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    void ThrowIfCompleted()
    {
        if (IsCompleted)
        {
            throw new InvalidOperationException("The unit of work is already committed or rolled back.");
        }
    }

    void Complete()
    {
        if (IsCompleted)
        {
            return;
        }

        IsCompleted = true;
        try
        {
            transaction?.Dispose();
        }
        finally
        {
            onCompleted(this);
        }
    }
}
