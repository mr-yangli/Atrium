using System.Data;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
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
        // One unit of work per scope, for the scope's whole lifetime: a second one would need the first
        // transaction's connection, and QuickSql pins a connection to a unit of work until it ends.
        if (_begun)
        {
            throw new InvalidOperationException(
                "This scope has already hosted a unit of work. Create a new scope for an independent transaction.");
        }

        options ??= new AtriumUnitOfWorkOptions();
        _begun = true;

        var transaction = options.IsTransactional
            ? BeginInCleanFlow(options.IsolationLevel)
            : null;

        _current = new AtriumQuickSqlUnitOfWork(options, transaction, OnCompleted, LogPostCommitFailure);
        return _current;
    }

    IQuickSqlTransaction BeginInCleanFlow(IsolationLevel isolationLevel)
    {
        // QuickSql's ambient transaction slot is an AsyncLocal, and an AsyncLocal written by a synchronous
        // callee stays in the caller's frame — ExecutionContext.SuppressFlow does not stop that, it only
        // stops contexts from being carried into new tasks. So beginning here, in this frame, would leave
        // the finished transaction visible to the next scope's ORM and QuickSql would refuse it as
        // "belongs to another orm instance". One work item away, the write cannot come back.
        // Statements still join the transaction through the session pin on this scoped ORM instance.
        try
        {
            return Task.Run(() => orm.BeginSessionTransaction(isolationLevel)).GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            // Keep the original failure type; a migration or request must see QuickSql's own message.
            ExceptionDispatchInfo.Capture(exception).Throw();
            throw;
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
