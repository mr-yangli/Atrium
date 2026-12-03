using Microsoft.Extensions.Options;
using QuickSql.Metadata;
using Atrium.Data;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Atrium.AuditLogging;

/// <inheritdoc />
public sealed class AtriumAuditValueRedactor(IOptions<AtriumAuditLoggingOptions> options) : IAtriumAuditValueRedactor
{
    const string Masked = "***";

    readonly AtriumAuditLoggingOptions _options = options.Value;

    public string? Describe(object? value, string propertyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        if (value is null)
        {
            return null;
        }

        if (_options.IsSensitive(propertyName))
        {
            return Masked;
        }

        return value switch
        {
            string text => Summarize(text),
            byte[] bytes => Hash(bytes),
            ReadOnlyMemory<byte> memory => Hash(memory.Span),
            _ => Summarize(System.Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)
                ?? value.GetType().Name),
        };
    }

    string Summarize(string value)
    {
        if (value.Length <= _options.MaxValueLength)
        {
            return value;
        }

        // Truncation alone would hide that two long values differ, so the digest keeps them comparable.
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{value[.._options.MaxValueLength]}…({Sha(value)})");
    }

    static string Hash(ReadOnlySpan<byte> bytes)
    {
        // Reporting only a length would let two different blobs look identical, so a short digest is kept.
        var digest = System.Security.Cryptography.SHA256.HashData(bytes);
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"binary({bytes.Length} bytes, sha256:{Convert.ToHexString(digest.AsSpan(0, 8)).ToLowerInvariant()})");
    }

    static string Sha(string value)
    {
        var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(digest.AsSpan(0, 8)).ToLowerInvariant();
    }
}
