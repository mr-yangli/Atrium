namespace Motte.Idempotency;

/// <summary>A bounded HTTP response snapshot to be durably replayed.</summary>
public sealed record MotteIdempotencyResponse(
    int StatusCode,
    string? ContentType,
    ReadOnlyMemory<byte> Body,
    IReadOnlyDictionary<string, string[]> Headers);
