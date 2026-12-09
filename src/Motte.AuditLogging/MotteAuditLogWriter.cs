using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuickSql;
using Motte.Data;
using Motte.Id;
using Motte.MultiTenancy;
using Motte.Security;
using Motte.Uow;

namespace Motte.AuditLogging;

/// <inheritdoc />
public sealed class MotteAuditLogWriter(
    QuickSqlOrm orm,
    IMotteIdGenerator ids,
    IMotteAuditValueRedactor redactor,
    IOptions<MotteAuditLoggingOptions> options,
    IMotteUnitOfWorkManager? unitOfWorkManager,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    TimeProvider clock,
    IMotteCorrelationIdProvider correlation,
    IEnumerable<IMotteAuditLogContributor> contributors,
    IServiceProvider services,
    ILogger<MotteAuditLogWriter>? logger) : IMotteAuditLogWriter, IMotteEntityChangeSink
{
    /// <summary>What the action column holds until the application or a contributor names the operation.</summary>
    public const string UnspecifiedAction = "unspecified";

    const int MaxErrors = 5;
    readonly List<IMotteAuditLogContributor> _contributors = [.. contributors];
    readonly List<MotteEntityChangeSet> _changes = [];
    readonly List<MotteAuditActionInfo> _actions = [];
    readonly List<Exception> _errors = [];
    string? _action;
    string? _routeAction;
    string? _responseBody;
    string? _responseContentType;
    MotteAuditRequestInfo? _request;
    long? _entryId;
    DateTime _startedAt;
    int _lastErrorOrdinal;
    bool _requestContext;
    bool _rootWritten;
    bool _preserveRecordedResult;
    bool _enlisted;

    /// <inheritdoc />
    public void BeginRequest(MotteAuditRequestInfo request)
    {
        if (!options.Value.IsEnabled)
        {
            return;
        }

        _request = request;
        _requestContext = true;
        // The route is recorded as a fallback rather than as the action itself: "POST" alone groups every write
        // in the application into one bucket, and the service method behind an endpoint — which a contributor
        // may know — is the better search key. The fallback is applied after the contributors ran.
        _routeAction ??= $"{request.Method} {request.Url.Split('?', 2)[0]}";
        EnsureStarted();
    }

    /// <inheritdoc />
    public void SetAction(string action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        _action = action;
        _ = EnsureStarted();
    }

    /// <inheritdoc />
    public void SetActionIfUnset(string action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        if (_action is null)
        {
            _action = action;
            _ = EnsureStarted();
        }
    }

    /// <inheritdoc />
    public void AddAction(MotteAuditActionInfo action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action.MethodName);
        if (!options.Value.IsEnabled)
        {
            return;
        }

        _actions.Add(action);
        EnsureEnlisted();
        EnsureStarted();
    }

    /// <inheritdoc />
    public void SetResponse(string? body, string? contentType)
    {
        _responseBody = body;
        _responseContentType = contentType;
    }

    /// <inheritdoc />
    public void AddError(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (!options.Value.IsEnabled || _errors.Count >= MaxErrors)
        {
            return;
        }

        _errors.Add(exception);
        EnsureEnlisted();
        EnsureStarted();
    }

    /// <inheritdoc />
    public void Record(MotteEntityChangeSet changeSet)
    {
        var settings = options.Value;
        if (!settings.IsEnabled || !settings.IsEntityHistoryEnabled(changeSet.EntityType))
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
    public bool HasWrittenRows => _rootWritten;

    /// <inheritdoc />
    public ValueTask SubmitAsync(
        string result = MotteAuditResult.Success,
        string? failureMessage = null,
        CancellationToken cancellationToken = default)
        => WriteAsync(result, statusCode: null, failureMessage, terminal: true, cancellationToken);

    /// <inheritdoc />
    public ValueTask CompleteRequestAsync(
        string result,
        int? statusCode = null,
        string? failureMessage = null,
        CancellationToken cancellationToken = default)
        => WriteAsync(result, statusCode, failureMessage, terminal: true, cancellationToken);

    /// <inheritdoc />
    public ValueTask FlushAsync(CancellationToken cancellationToken)
    {
        // A participant's own save runs before the commit, so nothing is pending outside a unit of work.
        if (unitOfWorkManager?.Current is not null)
        {
            return ValueTask.CompletedTask;
        }

        return SubmitAsync(MotteAuditResult.Success, null, cancellationToken);
    }

    /// <inheritdoc />
    ValueTask IMotteUnitOfWorkParticipant.SaveChangesAsync(CancellationToken cancellationToken)
        // Never terminal. The unit of work saves participants more than once when a pre-commit callback
        // produced writes, so a participant save that ended the operation would mint a second entry id and
        // insert a second root row for one operation inside one boundary. The boundary decides when the
        // operation is over — commit for a job, the middleware's completion for a request — and until then
        // the row identity stays, so a later pass updates the row it already wrote.
        => WriteAsync(MotteAuditResult.Success, statusCode: null, null, terminal: false, cancellationToken);

    /// <summary>
    /// Whether anything was recorded since the last write. A unit of work pass has nothing to commit when
    /// the request recorded nothing, and writing a root row for it would turn every read into an audit entry.
    /// </summary>
    bool HasBufferedRows => _changes.Count > 0 || _actions.Count > 0 || _errors.Count > 0;

    /// <inheritdoc />
    ValueTask IMotteUnitOfWorkParticipant.RollbackAsync(CancellationToken cancellationToken)
    {
        // Child rows were never committed. In a request context the entry id survives, because the request
        // itself did happen and is recorded as a failure by the middleware.
        _changes.Clear();
        _actions.Clear();
        _rootWritten = false;
        if (!_requestContext)
        {
            _errors.Clear();
            _action = null;
            _request = null;
            _responseBody = null;
            _responseContentType = null;
            _entryId = null;
        }

        return ValueTask.CompletedTask;
    }

    async ValueTask WriteAsync(
        string result,
        int? statusCode,
        string? failureMessage,
        bool terminal,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!settings.IsEnabled)
        {
            return;
        }

        if (result == MotteAuditResult.Success
            && !settings.IsEnabledForAnonymousUsers
            && !currentUser.IsAuthenticated)
        {
            if (terminal)
            {
                Reset();
            }

            return;
        }

        if (!terminal && _entryId is null)
        {
            return;
        }

        if (!terminal && !HasBufferedRows)
        {
            // A unit of work is committing and this request recorded nothing worth committing with it. The
            // middleware still completes the row if the request turned out to be worth a record on its own.
            return;
        }

        if (terminal && !_requestContext && _action is null && _changes.Count == 0 && _errors.Count == 0)
        {
            // Nothing was named and nothing changed, so there is no operation to record.
            return;
        }


        cancellationToken.ThrowIfCancellationRequested();
        EnsureStarted();

        try
        {
            await WriteRowsAsync(result, statusCode, failureMessage, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (settings.HideFailures)
        {
            // Documented deviation from ABP: capture failures surface by default, because an operation
            // whose audit row silently vanished is exactly what a compliance review is looking for.
            logger?.LogError(exception, "Motte audit write failed for action {Action}.", _action);
        }

        if (terminal)
        {
            Reset();
        }
    }

    async ValueTask WriteRowsAsync(
        string result,
        int? statusCode,
        string? failureMessage,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var entry = BuildEntry(settings, result, statusCode, failureMessage);
        Contribute(entry);

        // Precedence, once and in the open: a label the application set wins, then whatever a contributor
        // named, then the route, then the placeholder. The route could not be the first word because that
        // would leave a contributor with nothing to improve on.
        if (_action is not null)
        {
            entry.Action = _action;
        }
        else if (string.IsNullOrWhiteSpace(entry.Action))
        {
            entry.Action = _routeAction ?? UnspecifiedAction;
        }

        if (_rootWritten)
        {
            // The row already committed with the data it describes; only the late request fields move.
            var update = orm.Update<MotteAuditLogRecord>()
                .Set(record => record.DurationMilliseconds, entry.DurationMilliseconds)
                .Set(record => record.Action, entry.Action)
                .Set(record => record.ExtraProperties, entry.ExtraProperties)
                .Set(record => record.HttpStatusCode, entry.HttpStatusCode)
                .Set(record => record.ResponseBody, entry.ResponseBody)
                .Set(record => record.ResponseCaptured, entry.ResponseCaptured)
                .Where(record => record.Id == entry.Id);
            await (_preserveRecordedResult
                ? update
                : update
                    .Set(record => record.Result, entry.Result)
                    .Set(record => record.FailureMessage, entry.FailureMessage))
                .ExecuteAffrowsAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await orm.Insert(entry).ExecuteAffrowsAsync(cancellationToken).ConfigureAwait(false);
            _rootWritten = true;
        }

        await WriteChangesAsync(entry, cancellationToken).ConfigureAwait(false);
        await WriteActionsAsync(entry, cancellationToken).ConfigureAwait(false);
        await WriteErrorsAsync(entry, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs the registered contributors over the finished record. Each is guarded: an audit trail that
    /// vanishes because an enrichment threw would be the worse failure, so the error is logged and the row
    /// still goes out with everything the writer knows.
    /// </summary>
    void Contribute(MotteAuditLogRecord entry)
    {
        if (_contributors.Count == 0)
        {
            return;
        }

        var context = new MotteAuditLogContributionContext(services, entry, _request);
        foreach (var contributor in _contributors)
        {
            try
            {
                contributor.Contribute(context);
            }
            catch (Exception exception)
            {
                logger?.LogError(
                    exception,
                    "The audit log contributor '{Contributor}' failed. The audit row is written without its contribution.",
                    contributor.GetType().Name);
            }
        }
    }

    MotteAuditLogRecord BuildEntry(
        MotteAuditLoggingOptions settings,
        string result,
        int? statusCode,
        string? failureMessage)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var entry = new MotteAuditLogRecord
        {
            Id = _entryId!.Value,
            TenantId = currentTenant.Id,
            Application = Truncate(settings.ResolveApplicationName(), 64),
            ActorId = currentUser.IsAuthenticated ? currentUser.Id : null,
            ActorName = Truncate(currentUser.UserName, 64),
            // Empty until the precedence pass ran, so a contributor can tell "nobody named this".
            Action = _action ?? string.Empty,
            Result = result,
            CorrelationId = Truncate(correlation.CorrelationId, 64),
            ExecutionTime = _startedAt,
            DurationMilliseconds = (int)Math.Max(0, (now - _startedAt).TotalMilliseconds),
            FailureMessage = Truncate(redactor.SummarizeText(failureMessage, settings.MaxExceptionMessageLength), 512),
            MachineName = Truncate(settings.MachineName ?? Environment.MachineName, 128),
            HttpMethod = _request?.Method,
            Url = Truncate(RedactQuery(_request?.Url), 1024),
            HttpStatusCode = statusCode ?? _request?.StatusCode,
            ClientIpAddress = Truncate(_request?.ClientIpAddress, 64),
            BrowserUserAgent = Truncate(_request?.BrowserUserAgent, 512),
        };

        (entry.ResponseBody, entry.ResponseCaptured) = DescribeResponse(settings, entry);
        return entry;
    }

    /// <summary>
    /// Redacts query-string values by name. A token passed as <c>?refresh_token=…</c> is a credential in
    /// the audit table otherwise, and nothing else on this path would have masked it: the URL is stored as
    /// text, not walked by the JSON redactor.
    /// </summary>
    string? RedactQuery(string? url)
    {
        if (url is null)
        {
            return null;
        }

        var mark = url.IndexOf('?');
        if (mark < 0)
        {
            return url;
        }

        var builder = new StringBuilder(url, 0, mark + 1, url.Length);
        foreach (var pair in url[(mark + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (builder.Length > mark + 1)
            {
                builder.Append('&');
            }

            var equals = pair.IndexOf('=');
            if (equals < 0)
            {
                builder.Append(pair).Append('=');
                continue;
            }

            var name = pair[..equals];
            var value = redactor.Describe(Uri.UnescapeDataString(pair[(equals + 1)..]), name);
            builder.Append(name).Append('=').Append(Uri.EscapeDataString(value ?? string.Empty));
        }

        return builder.ToString();
    }

    (string? Body, bool Captured) DescribeResponse(MotteAuditLoggingOptions settings, MotteAuditLogRecord entry)
    {
        if (_responseBody is null
            || !settings.CaptureResponses
            || settings.IsResponseIgnored(entry.Url)
            || !settings.CapturesResponseFor(_responseContentType))
        {
            return (null, false);
        }

        // A JSON body is walked so its own credential-shaped members are masked; anything else is capped as text.
        var trimmed = _responseBody.AsSpan().TrimStart();
        if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '['))
        {
            return (Truncate(redactor.SummarizeText(_responseBody, settings.MaxResponseLength), 5120), true);
        }

        try
        {
            using var document = JsonDocument.Parse(
                _responseBody,
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return (Truncate(redactor.ToJson(document.RootElement, settings.MaxResponseLength), 5120), true);
        }
        catch (JsonException)
        {
            // A truncated or NDJSON body is still worth storing as text. Losing the audit row to a parser
            // error, after the response already reached the client, would be worse than an unstyled value.
            return (Truncate(redactor.SummarizeText(_responseBody, settings.MaxResponseLength), 5120), true);
        }
    }

    async ValueTask WriteChangesAsync(MotteAuditLogRecord entry, CancellationToken cancellationToken)
    {
        if (_changes.Count == 0)
        {
            return;
        }

        // Materialized first and inserted as one multi-row statement. One round trip per changed column
        // made the audit trail the most expensive part of a write: a save that touched fifty entities of
        // ten columns spent five hundred round trips inside the business transaction.
        var rows = new List<MotteAuditLogChangeRecord>();
        foreach (var changeSet in _changes)
        {
            if (changeSet.Changes.Count == 0)
            {
                rows.Add(NewChange(entry, changeSet, propertyName: null, original: null, updated: null));
                continue;
            }

            foreach (var change in changeSet.Changes)
            {
                rows.Add(NewChange(
                    entry,
                    changeSet,
                    change.PropertyName,
                    redactor.Describe(change.OldValue, change.PropertyName),
                    redactor.Describe(change.NewValue, change.PropertyName)));
            }
        }

        _changes.Clear();
        await InsertRowsAsync(rows, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes child rows in one statement. A single row keeps the single-row path, which is cheaper than a multi-value one.</summary>
    Task<int> InsertRowsAsync<T>(List<T> rows, CancellationToken cancellationToken)
        where T : class
        => rows.Count == 1
            ? orm.Insert(rows[0]).ExecuteAffrowsAsync(cancellationToken)
            : orm.InsertRange(rows).ExecuteAffrowsAsync(cancellationToken);

    MotteAuditLogChangeRecord NewChange(
        MotteAuditLogRecord entry,
        MotteEntityChangeSet changeSet,
        string? propertyName,
        string? original,
        string? updated) => new()
    {
        Id = ids.NextId(),
        TenantId = entry.TenantId,
        AuditLogId = entry.Id,
        EntityType = Truncate(changeSet.EntityTypeName, 128)!,
        EntityKey = Truncate(changeSet.EntityKey, 128),
        ChangeType = changeSet.Operation,
        PropertyName = Truncate(propertyName, 128),
        OriginalValue = Truncate(original, 1024),
        NewValue = Truncate(updated, 1024),
    };

    async ValueTask WriteActionsAsync(MotteAuditLogRecord entry, CancellationToken cancellationToken)
    {
        if (_actions.Count == 0)
        {
            return;
        }

        var settings = options.Value;
        var rows = new List<MotteAuditLogActionRecord>(_actions.Count);
        foreach (var action in _actions)
        {
            rows.Add(new MotteAuditLogActionRecord
            {
                Id = ids.NextId(),
                TenantId = entry.TenantId,
                AuditLogId = entry.Id,
                ServiceName = Truncate(action.ServiceName, 256),
                MethodName = Truncate(action.MethodName, 128),
                ParametersJson = settings.CaptureRequestParameters
                    ? Truncate(redactor.ToJson(action.Parameters, 4096), 4096)
                    : null,
                ExecutionTime = clock.GetUtcNow().UtcDateTime,
                DurationMilliseconds = action.DurationMilliseconds,
            });
        }

        _actions.Clear();
        await InsertRowsAsync(rows, cancellationToken).ConfigureAwait(false);
    }

    async ValueTask WriteErrorsAsync(MotteAuditLogRecord entry, CancellationToken cancellationToken)
    {
        if (_errors.Count == 0)
        {
            return;
        }

        var settings = options.Value;
        var ordinal = _lastErrorOrdinal;
        var rows = new List<MotteAuditLogErrorRecord>();
        foreach (var exception in Flatten(_errors))
        {
            rows.Add(new MotteAuditLogErrorRecord
            {
                Id = ids.NextId(),
                TenantId = entry.TenantId,
                AuditLogId = entry.Id,
                Ordinal = ++ordinal,
                ExceptionType = settings.IncludeExceptionType ? Truncate(exception.GetType().FullName, 256) : null,
                Message = settings.IncludeExceptionMessage
                    ? Truncate(redactor.SummarizeText(exception.Message, settings.MaxExceptionMessageLength), 1024)
                    : null,
                StackTrace = settings.IncludeExceptionStackTrace
                    ? Truncate(redactor.SummarizeText(exception.StackTrace, 4096), 4096)
                    : null,
                Data = settings.IncludeExceptionData && exception.Data.Count > 0
                    ? Truncate(redactor.ToJson(exception.Data, 2048), 2048)
                    : null,
            });
        }

        _lastErrorOrdinal = ordinal;
        _errors.Clear();
        await InsertRowsAsync(rows, cancellationToken).ConfigureAwait(false);
    }

    static IEnumerable<Exception> Flatten(IEnumerable<Exception> errors)
    {
        var seen = 0;
        foreach (var error in errors)
        {
            for (var exception = error; exception is not null && seen < MaxErrors; exception = exception.InnerException)
            {
                seen++;
                yield return exception;
            }
        }
    }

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

        // One flag is enough because the writer is scoped and a scope hosts exactly one unit of work: a
        // second Begin throws, so this instance can never face a new transaction to join.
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

    void Reset()
    {
        if (_requestContext)
        {
            // An explicit SubmitAsync inside a request recorded the application's own outcome before the
            // pipeline knew the status code. Keep the row identity so the middleware's completion can still
            // fill status, duration and response into that same row instead of leaving it half-written, and
            // keep the result the application chose.
            _changes.Clear();
            _actions.Clear();
            _errors.Clear();
            _action = null;
            _routeAction = null;
            _responseBody = null;
            _responseContentType = null;
            _preserveRecordedResult = _rootWritten;
            return;
        }

        _changes.Clear();
        _actions.Clear();
        _errors.Clear();
        _action = null;
        _routeAction = null;
        _request = null;
        _responseBody = null;
        _responseContentType = null;
        _entryId = null;
        _requestContext = false;
        _rootWritten = false;
        _lastErrorOrdinal = 0;
        _preserveRecordedResult = false;
    }

    static string? Truncate(string? value, int maximum)
    {
        if (value is not { Length: > 0 } || value.Length <= maximum)
        {
            return value;
        }

        // Cut before a surrogate pair, not through it: half an astral character is a question mark in the
        // reader's font and an invalid UTF-16 sequence everywhere else, and the values being truncated are
        // exactly the free-text ones (user agent, display name, stack frames).
        if (char.IsHighSurrogate(value[maximum - 1]))
        {
            maximum--;
        }

        return value[..maximum];
    }
}
