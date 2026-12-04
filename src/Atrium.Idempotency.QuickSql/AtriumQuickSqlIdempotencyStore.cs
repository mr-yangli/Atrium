using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QuickSql;
using Atrium.Uow;

namespace Atrium.Idempotency.QuickSql;

/// <summary>QuickSql implementation of the idempotency store, joining the ambient unit of work on completion.</summary>
/// <remarks>
/// Acquisition is committed immediately in its own short transaction so other requests can observe the
/// key as in progress. Completion is deliberately not committed by <see cref="CompleteAsync"/> when a
/// unit of work is active: the middleware commits it with the endpoint's business writes, which is what
/// prevents "business write persisted but key never completed".
/// </remarks>
public sealed class AtriumQuickSqlIdempotencyStore(
    QuickSqlOrm orm,
    IAtriumUnitOfWorkManager unitOfWorks,
    TimeProvider timeProvider) : IAtriumIdempotencyStore
{
    static readonly JsonSerializerOptions HeaderOptions = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public async ValueTask<AtriumIdempotencyAcquisition> TryAcquireAsync(
        string partitionKey,
        string operation,
        string idempotencyKey,
        ReadOnlyMemory<byte> requestFingerprint,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);

        var id = ComputeId(partitionKey, operation, idempotencyKey);
        var fingerprint = Convert.ToHexString(requestFingerprint.Span);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var expires = expiresAt.UtcDateTime;

        // Acquisition uses a single-row claim (insert or lease-guarded update) instead of an ambient
        // transaction: QuickSql's BeginTransaction writes an AsyncLocal slot that cannot be cleared from
        // an async callee, and a stale slot would make later requests join a finished transaction.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var existing = await orm.Select<AtriumIdempotencyRecord>()
                    .Where(record => record.Id == id)
                    .FirstOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);

                var decision = Decide(existing, fingerprint, now);
                if (decision is not null)
                {
                    return decision;
                }

                var leaseId = Guid.NewGuid().ToString("N");
                if (existing is null)
                {
                    try
                    {
                        await orm.Insert(new AtriumIdempotencyRecord
                        {
                            Id = id,
                            Fingerprint = fingerprint,
                            LeaseId = leaseId,
                            Status = AtriumIdempotencyRecord.InProgress,
                            ExpiresAt = expires,
                            CreatedAt = now,
                        }).ExecuteAffrowsAsync(cancellationToken).ConfigureAwait(false);
                        return new AtriumIdempotencyAcquisition(AtriumIdempotencyAcquisitionStatus.Acquired, leaseId);
                    }
                    catch (Exception exception) when (attempt == 0 && exception is not OperationCanceledException)
                    {
                        // A concurrent request claimed the key first; observe its row on the retry.
                        continue;
                    }
                }

                var affected = await orm.Update<AtriumIdempotencyRecord>()
                    .Set(record => record.Fingerprint, fingerprint)
                    .Set(record => record.LeaseId, leaseId)
                    .Set(record => record.Status, AtriumIdempotencyRecord.InProgress)
                    .Set(record => record.ExpiresAt, expires)
                    .Where(record => record.Id == id && record.LeaseId == existing!.LeaseId)
                    .ExecuteAffrowsAsync(cancellationToken).ConfigureAwait(false);
                if (affected > 0)
                {
                    return new AtriumIdempotencyAcquisition(AtriumIdempotencyAcquisitionStatus.Acquired, leaseId);
                }
            }
            catch (AtriumIdempotencyStoreUnavailableException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw new AtriumIdempotencyStoreUnavailableException(
                    "The idempotency key could not be acquired.", exception);
            }
        }

        throw new AtriumIdempotencyStoreUnavailableException("The idempotency key is contended; retry the request.");
    }

    /// <inheritdoc />
    public async ValueTask ReleaseAsync(
        string partitionKey,
        string operation,
        string idempotencyKey,
        string leaseId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseId);

        // Scoped to the lease: a retry that lost the race must not delete the winner's row. The identifier
        // is computed in memory first, because QuickSql cannot translate this helper inside a WHERE.
        var id = ComputeId(partitionKey, operation, idempotencyKey);
        await orm.Delete<AtriumIdempotencyRecord>()
            .Where(record => record.Id == id
                && record.LeaseId == leaseId
                && record.Status == AtriumIdempotencyRecord.InProgress)
            .ExecuteAffrowsAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask CompleteAsync(
        string partitionKey,
        string operation,
        string idempotencyKey,
        string leaseId,
        AtriumIdempotencyResponse response,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseId);
        ArgumentNullException.ThrowIfNull(response);

        var snapshot = new CompletionSnapshot(
            ComputeId(partitionKey, operation, idempotencyKey),
            leaseId,
            response.StatusCode,
            response.ContentType,
            response.Body.ToArray(),
            JsonSerializer.Serialize(response.Headers, HeaderOptions),
            expiresAt.UtcDateTime,
            timeProvider.GetUtcNow().UtcDateTime);

        try
        {
            var active = unitOfWorks.Current;
            if (active is { IsCompleted: false })
            {
                // Enlist instead of writing now: the middleware commits this with the business writes.
                active.Enlist(new CompletionParticipant(orm, snapshot));
                return;
            }

            var affected = await WriteCompletionAsync(orm, snapshot, cancellationToken).ConfigureAwait(false);
            if (affected == 0)
            {
                throw new AtriumIdempotencyStoreUnavailableException(
                    "The idempotency lease is no longer valid.");
            }
        }
        catch (AtriumIdempotencyStoreUnavailableException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new AtriumIdempotencyStoreUnavailableException(
                "The idempotency completion record could not be persisted.", exception);
        }
    }

    static AtriumIdempotencyAcquisition? Decide(AtriumIdempotencyRecord? existing, string fingerprint, DateTime now)
    {
        if (existing is null || existing.ExpiresAt <= now)
        {
            return null;
        }

        if (existing.Status == AtriumIdempotencyRecord.Completed)
        {
            return string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal)
                ? new AtriumIdempotencyAcquisition(
                    AtriumIdempotencyAcquisitionStatus.Replay,
                    Response: ReadResponse(existing))
                : new AtriumIdempotencyAcquisition(AtriumIdempotencyAcquisitionStatus.Conflict);
        }

        var remaining = existing.ExpiresAt - now;
        return new AtriumIdempotencyAcquisition(
            AtriumIdempotencyAcquisitionStatus.InProgress,
            RetryAfter: remaining < TimeSpan.FromSeconds(1)
                ? TimeSpan.FromSeconds(1)
                : TimeSpan.FromSeconds(Math.Min(30, remaining.TotalSeconds)));
    }

    static Task<int> WriteCompletionAsync(QuickSqlOrm orm, CompletionSnapshot snapshot, CancellationToken cancellationToken)
        => orm.Update<AtriumIdempotencyRecord>()
            .Set(record => record.Status, AtriumIdempotencyRecord.Completed)
            .Set(record => record.ResponseStatus, snapshot.StatusCode)
            .Set(record => record.ResponseContentType, snapshot.ContentType)
            .Set(record => record.ResponseBody, snapshot.Body)
            .Set(record => record.ResponseHeaders, snapshot.Headers)
            .Set(record => record.ExpiresAt, snapshot.ExpiresAt)
            .Set(record => record.CompletedAt, (DateTime?)snapshot.CompletedAt)
            .Where(record => record.Id == snapshot.Id
                && record.LeaseId == snapshot.LeaseId
                && record.Status == AtriumIdempotencyRecord.InProgress)
            .ExecuteAffrowsAsync(cancellationToken);

    static AtriumIdempotencyResponse ReadResponse(AtriumIdempotencyRecord record)
    {
        var headers = string.IsNullOrEmpty(record.ResponseHeaders)
            ? new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            : JsonSerializer.Deserialize<Dictionary<string, string[]>>(record.ResponseHeaders, HeaderOptions)
                ?? new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        return new AtriumIdempotencyResponse(
            record.ResponseStatus,
            record.ResponseContentType,
            record.ResponseBody ?? [],
            headers);
    }

    static string ComputeId(string partitionKey, string operation, string idempotencyKey)
    {
        var bytes = Encoding.UTF8.GetBytes($"{partitionKey}\n{operation}\n{idempotencyKey}");
        try
        {
            return Convert.ToHexString(SHA256.HashData(bytes));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    sealed record CompletionSnapshot(
        string Id,
        string LeaseId,
        int StatusCode,
        string? ContentType,
        byte[] Body,
        string Headers,
        DateTime ExpiresAt,
        DateTime CompletedAt);

    sealed class CompletionParticipant(QuickSqlOrm orm, CompletionSnapshot snapshot) : IAtriumUnitOfWorkParticipant
    {
        bool _written;

        public async ValueTask SaveChangesAsync(CancellationToken cancellationToken)
        {
            if (_written)
            {
                // A unit of work saves again when pre-commit work (a domain event drain, for instance)
                // needs flushing, and this participant is one-shot: the second pass would find the row
                // already Completed, see zero affected rows, and roll back a business write that was fine.
                return;
            }

            var affected = await WriteCompletionAsync(orm, snapshot, cancellationToken).ConfigureAwait(false);
            if (affected == 0)
            {
                // Failing the save fails the whole unit of work, so no business write can commit with a
                // completion record that was not actually written.
                throw new AtriumIdempotencyStoreUnavailableException("The idempotency lease is no longer valid.");
            }

            _written = true;
        }

        public ValueTask RollbackAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }
    }
}
