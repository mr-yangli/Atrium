namespace Atrium.Idempotency;

/// <summary>Describes the result of an atomic idempotency-key acquisition.</summary>
public sealed record AtriumIdempotencyAcquisition(
    AtriumIdempotencyAcquisitionStatus Status,
    string? LeaseId = null,
    AtriumIdempotencyResponse? Response = null,
    TimeSpan? RetryAfter = null);
