namespace Atrium.Idempotency;

/// <summary>A bounded HTTP response snapshot to be durably replayed.</summary>
public sealed record AtriumIdempotencyResponse(
    int StatusCode,
    string? ContentType,
    ReadOnlyMemory<byte> Body,
    IReadOnlyDictionary<string, string[]> Headers);
