namespace Atrium.Idempotency;

/// <summary>Provides atomic, durable acquisition and replay storage for idempotent operations.</summary>
/// <remarks>
/// Implementations must atomically compare the request fingerprint and acquire a key, and must durably
/// persist completed responses. A provider backed by a transactional store should enlist its completion
/// record in the ambient <c>Atrium.Uow</c> unit of work when one exists, so the business write and the
/// completion record commit together. There is no in-memory fallback.
/// </remarks>
public interface IAtriumIdempotencyStore
{
    /// <summary>Atomically acquires a key, detects conflicts, or returns a previously completed response.</summary>
    /// <remarks>The request-fingerprint memory is valid only for the duration of this call.</remarks>
    ValueTask<AtriumIdempotencyAcquisition> TryAcquireAsync(
        string partitionKey,
        string operation,
        string idempotencyKey,
        ReadOnlyMemory<byte> requestFingerprint,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken);

    /// <summary>
    /// Abandons an in-progress claim so the caller may retry immediately after a failure that left no
    /// response to replay. A lease that no longer matches, or a record already completed, is ignored: the
    /// completion of a request that did finish must never be undone by a losing retry.
    /// </summary>
    ValueTask ReleaseAsync(
        string partitionKey,
        string operation,
        string idempotencyKey,
        string leaseId,
        CancellationToken cancellationToken = default);

    /// <summary>Persists the response and completes the acquired key.</summary>
    /// <remarks>
    /// The provider must copy response data before returning and verify the lease ID. When an ambient
    /// unit of work is active, the completion record is enlisted but not committed by this call.
    /// A replay response must remain readable for the duration of the request that consumes it.
    /// </remarks>
    ValueTask CompleteAsync(
        string partitionKey,
        string operation,
        string idempotencyKey,
        string leaseId,
        AtriumIdempotencyResponse response,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken);
}
