namespace Atrium.AspNetCore.Crypto;

/// <summary>Versioned JSON envelope used for protected requests and responses.</summary>
public sealed record AtriumPayloadProtectionEnvelope(
    int Version,
    string KeyId,
    string RequestId,
    long IssuedAt,
    string Nonce,
    string Ciphertext,
    string Tag);
