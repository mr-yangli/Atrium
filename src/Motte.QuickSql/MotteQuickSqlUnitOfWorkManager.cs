using System.Data;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
using QuickSql;
using QuickSql.Transactions;
using Motte.Uow;

namespace Motte.QuickSql;

/// <summary>
/// Scoped manager that pins one transaction to the scoped QuickSql ORM for the lifetime of a unit of work.
/// </summary>
/// <remarks>
/// <c>BeginSessionTransaction</c> is deliberate: an application frame opens the unit of work, but the
/// statements execute in deeper async frames where an ambient <see cref="AsyncLocal{T}"/> write would no
/// longer be visible. Pinning to the scoped ORM makes every participating context join the same
/// transaction, because QuickSql's <c>SaveChanges</c> resolves the transaction from that ORM.
/// </remarks>
internal sealed class MotteQuickSqlUnitOfWorkManager(
    QuickSqlOrm orm,
    ILogger<MotteQuickSqlUnitOfWork>? logger) : IMotteUnitOfWorkManager
{

    MotteQuickSqlUnitOfWork? _current;
    bool _begun;

    /// <inheritdoc />
    public IMotteUnitOfWork? Current => _current;

    /// <inheritdoc />
    public IMotteUnitOfWork Begin(MotteUnitOfWorkOptions? options = null)
        // The adapter opens synchronously, so a completed ValueTask hands back its result without blocking.
        => BeginAsync(options).GetAwaiter().GetResult();

    /// <inheritdoc />
    public ValueTask<IMotteUnitOfWork> BeginAsync(
        MotteUnitOfWorkOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        // One unit of work per scope, for the scope's whole lifetime: a second one would need the first
        // transaction's connection, and QuickSql pins a connection to a unit of work until it ends.
        if (_begun)
        {
            throw new InvalidOperationException(
                "This scope has already hosted a unit of work. Create a new scope for an independent transaction.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        options ??= new MotteUnitOfWorkOptions();

        return BeginPinnedAsync(options);
    }

    // Async for the execution-context boundary alone; the body is synchronous, hence the completed task.
    async ValueTask<IMotteUnitOfWork> BeginPinnedAsync(MotteUnitOfWorkOptions options)
    {
        IQuickSqlTransaction? transaction = null;
        if (options.IsTransactional)
        {
            // Still inside this async method, so the ambient slot it writes dies with the method's context.
            // Statements join the transaction through the session pin on this scoped ORM instance.
            transaction = orm.BeginSessionTransaction(options.IsolationLevel);
        }

        await Task.CompletedTask.ConfigureAwait(false);

        _begun = true;
        _current = new MotteQuickSqlUnitOfWork(options, transaction, OnCompleted, LogPostCommitFailure);
        return _current;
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

    void OnCompleted(MotteQuickSqlUnitOfWork unitOfWork)
    {
        if (ReferenceEquals(_current, unitOfWork))
        {
            _current = null;
        }
    }
}
