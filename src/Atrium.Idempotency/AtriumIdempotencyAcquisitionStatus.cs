namespace Atrium.Idempotency;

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
