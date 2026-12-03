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

/// <summary>
/// Records operations and their entity changes, redacted, in the same transaction as the change.
/// </summary>
/// <remarks>
/// <para>
/// Writing the audit rows through the active unit of work is deliberate: an entry must not survive a
/// rollback that discarded the change it describes, and an operation that succeeded must not lose its
/// record because a later step failed. Rows therefore commit or vanish with the data.
/// </para>
/// <para>
/// Diagnostics logging is a separate concern. An audit entry is a business and security fact with its own
/// retention and query path, and it is not a copy of the data: changes store the new value only, redacted
/// and length-capped.
/// </para>
/// </remarks>
public interface IAtriumAuditLogWriter : IAtriumUnitOfWorkParticipant
{
    /// <summary>Names the operation being audited; overrides any previous name in this scope.</summary>
    void SetAction(string action);

    /// <summary>
    /// Writes the buffered entry and changes now. Call this to record a refusal or a failure that never
    /// reaches a commit; otherwise the unit of work flushes it when it saves.
    /// </summary>
    ValueTask SubmitAsync(
        string result = AtriumAuditResult.Success,
        string? failureMessage = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Filter for reading audit entries back.</summary>
/// <param name="FromUtc">Inclusive lower bound on execution time.</param>
/// <param name="ToUtc">Exclusive upper bound on execution time.</param>
/// <param name="ActorId">Actor identifier, when narrowing to one subject.</param>
/// <param name="Action">Exact action name, when narrowing to one operation.</param>
/// <param name="Take">Page size.</param>
/// <param name="Skip">Rows to skip.</param>
public readonly record struct AtriumAuditLogQuery(
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    string? ActorId = null,
    string? Action = null,
    int Take = 50,
    int Skip = 0);

/// <summary>Reads stored audit entries within the ambient tenant.</summary>
public interface IAtriumAuditLogQueryService
{
    /// <summary>Lists entries newest first.</summary>
    ValueTask<IReadOnlyList<AtriumAuditLogRecord>> FindAsync(
        AtriumAuditLogQuery filter,
        CancellationToken cancellationToken = default);

    /// <summary>Lists the changes recorded for one entry.</summary>
    ValueTask<IReadOnlyList<AtriumAuditLogChangeRecord>> GetChangesAsync(
        long auditLogId,
        CancellationToken cancellationToken = default);
}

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

/// <inheritdoc />
public sealed class AtriumAuditLogQueryService(
    QuickSqlOrm orm,
    IOptions<AtriumAuditLoggingOptions> options) : IAtriumAuditLogQueryService
{
    public async ValueTask<IReadOnlyList<AtriumAuditLogRecord>> FindAsync(
        AtriumAuditLogQuery filter,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(filter.Take, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(filter.Skip);
        cancellationToken.ThrowIfCancellationRequested();
        if (!options.Value.IsEnabled)
        {
            return [];
        }

        var from = filter.FromUtc;
        var to = filter.ToUtc;
        var actor = filter.ActorId;
        var action = filter.Action;
        var query = orm.Select<AtriumAuditLogRecord>();

        if (from is not null)
        {
            query = query.Where(record => record.ExecutionTime >= from.Value);
        }

        if (to is not null)
        {
            query = query.Where(record => record.ExecutionTime < to.Value);
        }

        if (!string.IsNullOrWhiteSpace(actor))
        {
            query = query.Where(record => record.ActorId == actor);
        }

        if (!string.IsNullOrWhiteSpace(action))
        {
            query = query.Where(record => record.Action == action);
        }

        return await query
            .OrderByDescending(static record => record.ExecutionTime)
            .Skip(filter.Skip)
            .Take(filter.Take)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<AtriumAuditLogChangeRecord>> GetChangesAsync(
        long auditLogId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await orm.Select<AtriumAuditLogChangeRecord>()
            .Where(record => record.AuditLogId == auditLogId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}

/// <summary>Contributes the audit tables to schema synchronization.</summary>
public sealed class AtriumAuditLoggingSchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(QuickSqlOrm orm)
    {
        orm.Schemas.Contract<AtriumAuditLogRecord>();
        orm.Schemas.Contract<AtriumAuditLogChangeRecord>();
    }
}

/// <summary>
/// Registers operation and entity-change auditing on top of the QuickSql conventions.
/// </summary>
[DependsOn(
    typeof(AtriumDataModule),
    typeof(AtriumSecurityModule),
    typeof(AtriumMultiTenancyAbstractionsModule),
    typeof(AtriumQuickSqlModule))]
public sealed class AtriumAuditLoggingModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        var services = context.Services;
        services.AddOptions<AtriumAuditLoggingOptions>()
            .Validate(
                static options =>
                {
                    try
                    {
                        options.Validate();
                        return true;
                    }
                    catch (ArgumentException)
                    {
                        return false;
                    }
                },
                "AtriumAuditLoggingOptions requires MaxValueLength between 16 and 1000.")
            .ValidateOnStart();

        services.TryAddSingleton<IAtriumAuditValueRedactor, AtriumAuditValueRedactor>();
        services.AddSingleton<IQuickSqlSchemaContributor, AtriumAuditLoggingSchemaContributor>();

        // One scoped instance serves as the change sink, the writer, and the unit of work participant.
        services.TryAddScoped<AtriumAuditLogWriter>();
        services.TryAddScoped<IAtriumAuditLogWriter>(static provider => provider.GetRequiredService<AtriumAuditLogWriter>());
        services.TryAddScoped<IAtriumEntityChangeSink>(static provider => provider.GetRequiredService<AtriumAuditLogWriter>());
        services.TryAddScoped<IAtriumAuditLogQueryService, AtriumAuditLogQueryService>();
    }
}
