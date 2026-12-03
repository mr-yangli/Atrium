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
