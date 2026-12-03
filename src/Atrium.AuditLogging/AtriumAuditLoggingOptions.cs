using Microsoft.Extensions.Options;
using QuickSql.Metadata;
using Atrium.Data;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Atrium.AuditLogging;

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
