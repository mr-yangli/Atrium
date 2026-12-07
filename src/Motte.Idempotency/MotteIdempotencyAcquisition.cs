namespace Motte.Idempotency;

/// <summary>Describes the result of an atomic idempotency-key acquisition.</summary>
public sealed record MotteIdempotencyAcquisition(
    MotteIdempotencyAcquisitionStatus Status,
    string? LeaseId = null,
    MotteIdempotencyResponse? Response = null,
    TimeSpan? RetryAfter = null);
