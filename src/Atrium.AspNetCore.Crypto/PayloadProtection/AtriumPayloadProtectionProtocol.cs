using System.Globalization;
using System.Text;

namespace Atrium.AspNetCore.Crypto;

/// <summary>Constants and authenticated-data construction for the Atrium payload protection protocol.</summary>
public static class AtriumPayloadProtectionProtocol
{
    /// <summary>The current wire protocol version.</summary>
    public const int CurrentVersion = 1;

    /// <summary>The AES-GCM nonce size in bytes.</summary>
    public const int NonceSize = 12;

    /// <summary>The AES-GCM authentication tag size in bytes.</summary>
    public const int TagSize = 16;

    /// <summary>The JSON media type used for encrypted payload envelopes.</summary>
    public const string MediaType = "application/json";

    /// <summary>
    /// Creates the canonical UTF-8 additional authenticated data for a request or response.
    /// Clients must use the exact escaped path-and-query received by the server.
    /// Request envelopes use status code zero; response envelopes use the actual HTTP status code.
    /// </summary>
    public static byte[] CreateAssociatedData(
        bool isResponse,
        string method,
        string escapedPathAndQuery,
        string keyId,
        string requestId,
        long issuedAt,
        int statusCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentNullException.ThrowIfNull(escapedPathAndQuery);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);

        var canonical = string.Join(
            "\n",
            "atrium-payload",
            CurrentVersion.ToString(CultureInfo.InvariantCulture),
            isResponse ? "response" : "request",
            method.ToUpperInvariant(),
            escapedPathAndQuery,
            keyId,
            requestId,
            issuedAt.ToString(CultureInfo.InvariantCulture),
            statusCode.ToString(CultureInfo.InvariantCulture));
        return Encoding.UTF8.GetBytes(canonical);
    }
}
