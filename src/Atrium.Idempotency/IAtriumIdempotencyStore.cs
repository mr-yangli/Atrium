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
