namespace Spark.AspNetCore.Idempotency;

/// <summary>Provides atomic, durable acquisition and replay storage for idempotent API operations.</summary>
/// <remarks>
/// Implementations must atomically compare the request fingerprint and acquire a key, and must
/// durably persist completed responses. Production implementations should enlist completion in the
/// same database transaction as the business write; no in-memory fallback is provided.
/// </remarks>
public interface ISparkIdempotencyStore
{
    /// <summary>Atomically acquires a key, detects conflicts, or returns a previously completed response.</summary>
    /// <remarks>The request-fingerprint memory is valid only for the duration of this call.</remarks>
    ValueTask<SparkIdempotencyAcquisition> TryAcquireAsync(
        string partitionKey,
        string operation,
        string idempotencyKey,
        ReadOnlyMemory<byte> requestFingerprint,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken);

    /// <summary>Persists the response and completes the acquired key.</summary>
    /// <remarks>
    /// The provider must copy response data before returning and verify the lease ID. A replay response
    /// must remain readable for the duration of the request that consumes it.
    /// </remarks>
    ValueTask CompleteAsync(
        string partitionKey,
        string operation,
        string idempotencyKey,
        string leaseId,
        SparkIdempotencyResponse response,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken);
}

/// <summary>Indicates that the idempotency store cannot safely acquire or persist a key.</summary>
public sealed class SparkIdempotencyStoreUnavailableException : Exception
{
    /// <summary>Creates a store-unavailable exception.</summary>
    public SparkIdempotencyStoreUnavailableException()
        : base("The idempotency store is unavailable.")
    {
    }

    /// <summary>Creates a store-unavailable exception with provider diagnostics.</summary>
    public SparkIdempotencyStoreUnavailableException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>Describes the result of an atomic idempotency-key acquisition.</summary>
public sealed record SparkIdempotencyAcquisition(
    SparkIdempotencyAcquisitionStatus Status,
    string? LeaseId = null,
    SparkIdempotencyResponse? Response = null,
    TimeSpan? RetryAfter = null);

/// <summary>Possible outcomes from an idempotency store acquisition.</summary>
public enum SparkIdempotencyAcquisitionStatus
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
public sealed record SparkIdempotencyResponse(
    int StatusCode,
    string? ContentType,
    ReadOnlyMemory<byte> Body,
    IReadOnlyDictionary<string, string[]> Headers);
