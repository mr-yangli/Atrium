using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QuickSql;
using Spark.Idempotency;
using Spark.Uow;

namespace Spark.Idempotency.QuickSql;

/// <summary>Persistent idempotency key record. The stable key keeps the table bounded by (partition, operation, key).</summary>
[Table("SparkIdempotency")]
public sealed class SparkIdempotencyRecord
{
    internal const int InProgress = 1;
    internal const int Completed = 2;

    /// <summary>Stable hash of partition, operation and idempotency key.</summary>
    [Key]
    [MaxLength(64)]
    public string Id { get; set; } = string.Empty;

    /// <summary>Hex SHA-256 of the request fingerprint.</summary>
    [MaxLength(64)]
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>Lease owned by the request currently executing the operation.</summary>
    [MaxLength(64)]
    public string LeaseId { get; set; } = string.Empty;

    /// <summary><see cref="InProgress"/> or <see cref="Completed"/>.</summary>
    public int Status { get; set; }

    /// <summary>UTC instant after which the key may be reused.</summary>
    public DateTime ExpiresAt { get; set; }

    public int ResponseStatus { get; set; }

    public string? ResponseContentType { get; set; }

    public byte[]? ResponseBody { get; set; }

    public string ResponseHeaders { get; set; } = "{}";

    public DateTime CreatedAt { get; set; }

    public DateTime? CompletedAt { get; set; }
}

/// <summary>QuickSql implementation of the idempotency store, joining the ambient unit of work on completion.</summary>
/// <remarks>
/// Acquisition is committed immediately in its own short transaction so other requests can observe the
/// key as in progress. Completion is deliberately not committed by <see cref="CompleteAsync"/> when a
/// unit of work is active: the middleware commits it with the endpoint's business writes, which is what
/// prevents "business write persisted but key never completed".
/// </remarks>
public sealed class SparkQuickSqlIdempotencyStore(
    QuickSqlOrm orm,
    ISparkUnitOfWorkManager unitOfWorks,
    TimeProvider timeProvider) : ISparkIdempotencyStore
{
    static readonly JsonSerializerOptions HeaderOptions = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public async ValueTask<SparkIdempotencyAcquisition> TryAcquireAsync(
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
                var existing = await orm.Select<SparkIdempotencyRecord>()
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
                        await orm.Insert(new SparkIdempotencyRecord
                        {
                            Id = id,
                            Fingerprint = fingerprint,
                            LeaseId = leaseId,
                            Status = SparkIdempotencyRecord.InProgress,
                            ExpiresAt = expires,
                            CreatedAt = now,
                        }).ExecuteAffrowsAsync(cancellationToken).ConfigureAwait(false);
                        return new SparkIdempotencyAcquisition(SparkIdempotencyAcquisitionStatus.Acquired, leaseId);
                    }
                    catch (Exception exception) when (attempt == 0 && exception is not OperationCanceledException)
                    {
                        // A concurrent request claimed the key first; observe its row on the retry.
                        continue;
                    }
                }

                var affected = await orm.Update<SparkIdempotencyRecord>()
                    .Set(record => record.Fingerprint, fingerprint)
                    .Set(record => record.LeaseId, leaseId)
                    .Set(record => record.Status, SparkIdempotencyRecord.InProgress)
                    .Set(record => record.ExpiresAt, expires)
                    .Where(record => record.Id == id && record.LeaseId == existing!.LeaseId)
                    .ExecuteAffrowsAsync(cancellationToken).ConfigureAwait(false);
                if (affected > 0)
                {
                    return new SparkIdempotencyAcquisition(SparkIdempotencyAcquisitionStatus.Acquired, leaseId);
                }
            }
            catch (SparkIdempotencyStoreUnavailableException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw new SparkIdempotencyStoreUnavailableException(
                    "The idempotency key could not be acquired.", exception);
            }
        }

        throw new SparkIdempotencyStoreUnavailableException("The idempotency key is contended; retry the request.");
    }

    /// <inheritdoc />
    public async ValueTask CompleteAsync(
        string partitionKey,
        string operation,
        string idempotencyKey,
        string leaseId,
        SparkIdempotencyResponse response,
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
                throw new SparkIdempotencyStoreUnavailableException(
                    "The idempotency lease is no longer valid.");
            }
        }
        catch (SparkIdempotencyStoreUnavailableException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new SparkIdempotencyStoreUnavailableException(
                "The idempotency completion record could not be persisted.", exception);
        }
    }

    static SparkIdempotencyAcquisition? Decide(SparkIdempotencyRecord? existing, string fingerprint, DateTime now)
    {
        if (existing is null || existing.ExpiresAt <= now)
        {
            return null;
        }

        if (existing.Status == SparkIdempotencyRecord.Completed)
        {
            return string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal)
                ? new SparkIdempotencyAcquisition(
                    SparkIdempotencyAcquisitionStatus.Replay,
                    Response: ReadResponse(existing))
                : new SparkIdempotencyAcquisition(SparkIdempotencyAcquisitionStatus.Conflict);
        }

        var remaining = existing.ExpiresAt - now;
        return new SparkIdempotencyAcquisition(
            SparkIdempotencyAcquisitionStatus.InProgress,
            RetryAfter: remaining < TimeSpan.FromSeconds(1)
                ? TimeSpan.FromSeconds(1)
                : TimeSpan.FromSeconds(Math.Min(30, remaining.TotalSeconds)));
    }

    static Task<int> WriteCompletionAsync(QuickSqlOrm orm, CompletionSnapshot snapshot, CancellationToken cancellationToken)
        => orm.Update<SparkIdempotencyRecord>()
            .Set(record => record.Status, SparkIdempotencyRecord.Completed)
            .Set(record => record.ResponseStatus, snapshot.StatusCode)
            .Set(record => record.ResponseContentType, snapshot.ContentType)
            .Set(record => record.ResponseBody, snapshot.Body)
            .Set(record => record.ResponseHeaders, snapshot.Headers)
            .Set(record => record.ExpiresAt, snapshot.ExpiresAt)
            .Set(record => record.CompletedAt, (DateTime?)snapshot.CompletedAt)
            .Where(record => record.Id == snapshot.Id
                && record.LeaseId == snapshot.LeaseId
                && record.Status == SparkIdempotencyRecord.InProgress)
            .ExecuteAffrowsAsync(cancellationToken);

    static SparkIdempotencyResponse ReadResponse(SparkIdempotencyRecord record)
    {
        var headers = string.IsNullOrEmpty(record.ResponseHeaders)
            ? new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            : JsonSerializer.Deserialize<Dictionary<string, string[]>>(record.ResponseHeaders, HeaderOptions)
                ?? new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        return new SparkIdempotencyResponse(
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

    sealed class CompletionParticipant(QuickSqlOrm orm, CompletionSnapshot snapshot) : ISparkUnitOfWorkParticipant
    {
        public async ValueTask SaveChangesAsync(CancellationToken cancellationToken)
        {
            var affected = await WriteCompletionAsync(orm, snapshot, cancellationToken).ConfigureAwait(false);
            if (affected == 0)
            {
                // Failing the save fails the whole unit of work, so no business write can commit with a
                // completion record that was not actually written.
                throw new SparkIdempotencyStoreUnavailableException("The idempotency lease is no longer valid.");
            }
        }

        public ValueTask RollbackAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }
    }
}
