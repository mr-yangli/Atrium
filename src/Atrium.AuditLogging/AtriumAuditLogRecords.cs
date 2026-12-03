using Microsoft.Extensions.Options;
using QuickSql.Metadata;
using Atrium.Data;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Atrium.AuditLogging;

/// <summary>One completed operation, with the changes it produced linked by identifier.</summary>
[Table("AtriumAuditLog")]
[Index(nameof(TenantId), nameof(ExecutionTime))]
[Index(nameof(ActorId))]
public sealed class AtriumAuditLogRecord : ITenantEntity
{
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    /// <inheritdoc />
    public long? TenantId { get; set; }

    [StringLength(64)]
    public string? ActorId { get; set; }

    [StringLength(64)]
    public string? ActorName { get; set; }

    /// <summary>What was attempted, named by the application rather than by a route.</summary>
    [Required]
    [StringLength(128)]
    public string Action { get; set; } = string.Empty;

    /// <summary>One of <c>success</c>, <c>failure</c>, or <c>denied</c>.</summary>
    [Required]
    [StringLength(16)]
    public string Result { get; set; } = AtriumAuditResult.Success;

    [StringLength(64)]
    public string? CorrelationId { get; set; }

    public DateTime ExecutionTime { get; set; }

    public int DurationMilliseconds { get; set; }

    /// <summary>Safe failure text; never a stack trace, connection string, or credential.</summary>
    [StringLength(512)]
    public string? FailureMessage { get; set; }

    [StringLength(128)]
    public string? MachineName { get; set; }
}

/// <summary>One redacted column change belonging to an audit entry.</summary>
[Table("AtriumAuditLogChange")]
[Index(nameof(AuditLogId))]
public sealed class AtriumAuditLogChangeRecord : ITenantEntity
{
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    /// <inheritdoc />
    public long? TenantId { get; set; }

    public long AuditLogId { get; set; }

    [Required]
    [StringLength(128)]
    public string EntityType { get; set; } = string.Empty;

    [StringLength(128)]
    public string? EntityKey { get; set; }

    /// <summary>One of <c>inserted</c>, <c>updated</c>, or <c>deleted</c>.</summary>
    [Required]
    [StringLength(16)]
    public string ChangeType { get; set; } = string.Empty;

    [StringLength(128)]
    public string? PropertyName { get; set; }

    /// <summary>Redacted new value. Old values are not stored, because the audit table must not become a copy of the data it describes.</summary>
    [StringLength(1024)]
    public string? NewValue { get; set; }
}

/// <summary>Outcome vocabulary for audit entries.</summary>
public static class AtriumAuditResult
{
    /// <summary>The operation completed.</summary>
    public const string Success = "success";

    /// <summary>The operation failed.</summary>
    public const string Failure = "failure";

    /// <summary>Authorization refused the operation.</summary>
    public const string Denied = "denied";
}

/// <summary>
/// Turns a column value into text that is safe to keep long term.
/// </summary>
/// <remarks>
/// Audit rows outlive the request that produced them, so a credential captured here is a leaked
/// credential. Anything the policy cannot describe within the configured length is replaced by a hash
/// plus its length, which still lets an investigator confirm two entries matched without revealing value.
/// </remarks>
public interface IAtriumAuditValueRedactor
{
    /// <summary>Describes one value for storage.</summary>
    string? Describe(object? value, string propertyName);
}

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

/// <summary>Audit settings.</summary>
public sealed class AtriumAuditLoggingOptions
{
    static readonly string[] BuiltinSensitiveNames =
    [
        "password", "secret", "token", "credential", "authorization", "cookie",
        "connectionstring", "certificate", "privatekey", "apikey", "accesskey",
        "refreshtoken", "securitystamp", "concurrencystamp", "salt", "hash",
    ];

    /// <summary>Gets or sets whether entity-change capture is enabled at all.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Maximum characters stored per value; longer values are summarized with a digest.</summary>
    public int MaxValueLength { get; set; } = 256;

    /// <summary>Additional property names treated as sensitive, matched case-insensitively as substrings.</summary>
    public List<string> SensitivePropertyNames { get; } = [];

    /// <summary>Machine name recorded on entries; defaults to the environment machine name.</summary>
    public string? MachineName { get; set; }

    internal bool IsSensitive(string propertyName)
    {
        foreach (var needle in SensitivePropertyNames)
        {
            if (propertyName.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var normalized = propertyName.ToLowerInvariant();
        foreach (var needle in BuiltinSensitiveNames)
        {
            if (normalized.Contains(needle, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    internal void Validate()
    {
        if (MaxValueLength is < 16 or > 1000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxValueLength),
                MaxValueLength,
                "Audit values must be capped between 16 and 1000 characters.");
        }
    }
}
