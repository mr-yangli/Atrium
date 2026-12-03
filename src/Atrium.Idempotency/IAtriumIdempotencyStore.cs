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

/// <summary>Indicates that the idempotency store cannot safely acquire or persist a key.</summary>
public sealed class AtriumIdempotencyStoreUnavailableException : Exception
{
    /// <summary>Creates a store-unavailable exception.</summary>
    public AtriumIdempotencyStoreUnavailableException()
        : base("The idempotency store is unavailable.")
    {
    }

    /// <summary>Creates a store-unavailable exception with provider diagnostics.</summary>
    /// <param name="message">Safe diagnostic message.</param>
    /// <param name="innerException">Underlying failure, kept server-side.</param>
    public AtriumIdempotencyStoreUnavailableException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>Describes the result of an atomic idempotency-key acquisition.</summary>
public sealed record AtriumIdempotencyAcquisition(
    AtriumIdempotencyAcquisitionStatus Status,
    string? LeaseId = null,
    AtriumIdempotencyResponse? Response = null,
    TimeSpan? RetryAfter = null);

/// <summary>Possible outcomes from an idempotency store acquisition.</summary>
public enum AtriumIdempotencyAcquisitionStatus
{
    /// <summary>The caller owns the key and may execute the operation.</summary>
    Acquired,

    /// <summary>The same key and request fingerprint are currently being processed.</summary>
    InProgress,

    /// <summary>The same key was previously completed with a response.</summary>
    Replay,

    /// <summary>The key was previously used with a different request fingerprint.</summary>
    Conflict
}

/// <summary>A bounded HTTP response snapshot to be durably replayed.</summary>
public sealed record AtriumIdempotencyResponse(
    int StatusCode,
    string? ContentType,
    ReadOnlyMemory<byte> Body,
    IReadOnlyDictionary<string, string[]> Headers);
