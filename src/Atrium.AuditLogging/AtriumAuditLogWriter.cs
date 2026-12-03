using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using QuickSql;
using Atrium.Data;
using Atrium.Id;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.QuickSql;
using Atrium.Security;
using Atrium.Uow;

namespace Atrium.AuditLogging;

/// <inheritdoc />
public sealed class AtriumAuditLogWriter(
    QuickSqlOrm orm,
    IAtriumIdGenerator ids,
    IAtriumAuditValueRedactor redactor,
    IOptions<AtriumAuditLoggingOptions> options,
    IAtriumUnitOfWorkManager? unitOfWorkManager,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    TimeProvider clock) : IAtriumAuditLogWriter, IAtriumEntityChangeSink
{
    readonly List<AtriumEntityChangeSet> _changes = [];
    string? _action;
    long? _entryId;
    DateTime _startedAt;
    bool _enlisted;

    /// <inheritdoc />
    public void SetAction(string action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        _action = action;
        _ = EnsureStarted();
    }

    /// <inheritdoc />
    public void Record(AtriumEntityChangeSet changeSet)
    {
        if (!options.Value.IsEnabled)
        {
            return;
        }


        // A context can save without the application naming an action; the entity type then describes it.
        _action ??= $"entity:{changeSet.EntityTypeName}";
        EnsureEnlisted();
        EnsureStarted();
        _changes.Add(changeSet);
    }

    /// <inheritdoc />
    public async ValueTask SubmitAsync(
        string result = AtriumAuditResult.Success,
        string? failureMessage = null,
        CancellationToken cancellationToken = default)
    {
        if (!options.Value.IsEnabled || (_action is null && _changes.Count == 0))
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        EnsureStarted();

        var now = clock.GetUtcNow().UtcDateTime;
        var entryId = _entryId!.Value;
        var entry = new AtriumAuditLogRecord
        {
            Id = entryId,
            TenantId = currentTenant.Id,
            ActorId = currentUser.IsAuthenticated ? currentUser.Id : null,
            ActorName = currentUser.UserName,
            Action = _action!,
            Result = result,
            CorrelationId = Activity.Current?.TraceId.ToHexString(),
            ExecutionTime = _startedAt,
            DurationMilliseconds = (int)Math.Max(0, (now - _startedAt).TotalMilliseconds),
            FailureMessage = Truncate(failureMessage, 512),
            MachineName = options.Value.MachineName ?? Environment.MachineName,
        };

        await orm.Insert(entry).ExecuteAffrowsAsync(cancellationToken).ConfigureAwait(false);

        foreach (var changeSet in _changes)
        {
            await WriteChangesAsync(entry, changeSet, cancellationToken).ConfigureAwait(false);
        }

        _changes.Clear();
        _action = null;
        _entryId = null;
    }

    /// <inheritdoc />
    public ValueTask FlushAsync(CancellationToken cancellationToken)
    {
        // A participant's own save runs before the commit, so nothing is pending outside a unit of work.
        if (unitOfWorkManager?.Current is not null)
        {
            return ValueTask.CompletedTask;
        }

        return SubmitAsync(AtriumAuditResult.Success, null, cancellationToken);
    }

    /// <inheritdoc />
    ValueTask IAtriumUnitOfWorkParticipant.SaveChangesAsync(CancellationToken cancellationToken)
        // The unit of work saves participants before committing, so audit rows share the transaction.
        => SubmitAsync(AtriumAuditResult.Success, null, cancellationToken);

    /// <inheritdoc />
    ValueTask IAtriumUnitOfWorkParticipant.RollbackAsync(CancellationToken cancellationToken)
    {
        // Pending rows were never committed, and the tracker discards them with the transaction.
        _changes.Clear();
        _action = null;
        _entryId = null;
        return ValueTask.CompletedTask;
    }

    async ValueTask WriteChangesAsync(
        AtriumAuditLogRecord entry,
        AtriumEntityChangeSet changeSet,
        CancellationToken cancellationToken)
    {
        if (changeSet.Changes.Count == 0)
        {
            await orm.Insert(NewChange(entry, changeSet, propertyName: null, value: null))
                .ExecuteAffrowsAsync(cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        foreach (var change in changeSet.Changes)
        {
            await orm.Insert(NewChange(
                    entry,
                    changeSet,
                    change.PropertyName,
                    redactor.Describe(change.NewValue, change.PropertyName)))
                .ExecuteAffrowsAsync(cancellationToken)
                .ConfigureAwait(false);
        }
    }

    AtriumAuditLogChangeRecord NewChange(
        AtriumAuditLogRecord entry,
        AtriumEntityChangeSet changeSet,
        string? propertyName,
        string? value) => new()
    {
        Id = ids.NextId(),
        TenantId = entry.TenantId,
        AuditLogId = entry.Id,
        EntityType = changeSet.EntityTypeName,
        EntityKey = changeSet.EntityKey,
        ChangeType = changeSet.Operation,
        PropertyName = propertyName,
        NewValue = value,
    };

    void EnsureEnlisted()
    {
        if (_enlisted)
        {
            return;
        }

        var unitOfWork = unitOfWorkManager?.Current;
        if (unitOfWork is null)
        {
            return;
        }

        unitOfWork.Enlist(this);
        _enlisted = true;
    }

    long EnsureStarted()
    {
        if (_entryId is { } existing)
        {
            return existing;
        }

        _entryId = ids.NextId();
        _startedAt = clock.GetUtcNow().UtcDateTime;
        return _entryId.Value;
    }

    static string? Truncate(string? value, int maximum)
        => value is { Length: > 0 } && value.Length > maximum ? value[..maximum] : value;
}
