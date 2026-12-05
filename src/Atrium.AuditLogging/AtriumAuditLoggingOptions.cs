using System.Reflection;

namespace Atrium.AuditLogging;

/// <summary>
/// Audit settings, named exactly as recorded in <c>docs/architecture.md</c> §11.1.2.
/// </summary>
/// <remarks>
/// Every option here is consumed by the capture path; an option that changes nothing would read as a
/// supported knob and mislead a security review.
/// </remarks>
public sealed class AtriumAuditLoggingOptions
{
    static readonly string[] BuiltinSensitiveNames =
    [
        "password", "secret", "token", "credential", "authorization", "cookie",
        "connectionstring", "certificate", "privatekey", "apikey", "accesskey",
        "refreshtoken", "securitystamp", "concurrencystamp", "salt", "hash",
    ];

    /// <summary>Gets or sets whether auditing is enabled at all.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Application recorded on each entry, so several apps can share one audit table.</summary>
    public string? ApplicationName { get; set; }

    /// <summary>Whether operations with no authenticated actor are recorded.</summary>
    public bool IsEnabledForAnonymousUsers { get; set; } = true;

    /// <summary>Whether GET/HEAD/OPTIONS requests are recorded; failures are recorded regardless.</summary>
    public bool IsEnabledForSafeRequests { get; set; }

    /// <summary>Whether a failed or denied operation is recorded even when a filter would exclude it.</summary>
    public bool AlwaysRecordOnFailure { get; set; } = true;

    /// <summary>URL prefixes never recorded, matched case-insensitively against the request path.</summary>
    public List<string> IgnoredUrlPrefixes { get; } = [];

    /// <summary>Entity type names whose column changes are never recorded.</summary>
    public List<string> IgnoredEntityTypeNames { get; } = [];

    /// <summary>
    /// Entity types allowed into change history. An empty list means every entity except those named in
    /// <see cref="IgnoredEntityTypeNames"/>, which is the documented default of capturing changes.
    /// </summary>
    public List<Func<Type, bool>> EntityHistorySelectors { get; } = [];

    /// <summary>Whether service/method parameter values are serialized onto action rows.</summary>
    public bool CaptureRequestParameters { get; set; } = true;

    /// <summary>Maximum characters stored per value; longer values are summarized with a digest.</summary>
    public int MaxValueLength { get; set; } = 256;

    /// <summary>Extra names masked as credentials, matched case-insensitively as substrings.</summary>
    public List<string> SensitiveParameterNames { get; } = [];

    /// <summary>Additional property names treated as sensitive, matched case-insensitively as substrings.</summary>
    public List<string> SensitivePropertyNames { get; } = [];

    /// <summary>Parameter names dropped instead of masked: the name is kept, the value stored as null.</summary>
    public List<string> IgnoredParameterNames { get; } = [];

    /// <summary>Property names dropped instead of masked: the name is kept, the value stored as null.</summary>
    public List<string> IgnoredPropertyNames { get; } = [];

    /// <summary>Whether response bodies are stored. Off by default: a body can contain anything.</summary>
    public bool CaptureResponses { get; set; }

    /// <summary>Maximum characters stored per response body; longer bodies are summarized with a digest.</summary>
    public int MaxResponseLength { get; set; } = 4096;

    /// <summary>Content types whose bodies may be stored; anything else is only counted.</summary>
    public List<string> ResponseContentTypes { get; } = ["application/json"];

    /// <summary>
    /// Path prefixes whose response bodies are never stored. Sign-in endpoints stay listed so a refresh
    /// token cannot reach the audit table even when response capture is switched on.
    /// </summary>
    public List<string> IgnoredResponsePathPrefixes { get; } = ["/api/auth"];

    /// <summary>Whether the exception type name is recorded.</summary>
    public bool IncludeExceptionType { get; set; } = true;

    /// <summary>Whether the exception message is recorded.</summary>
    public bool IncludeExceptionMessage { get; set; } = true;

    /// <summary>Maximum characters stored per exception message.</summary>
    public int MaxExceptionMessageLength { get; set; } = 512;

    /// <summary>Whether stack traces are recorded. Off by default: frames carry paths, arguments, internals.</summary>
    public bool IncludeExceptionStackTrace { get; set; }

    /// <summary>Whether the exception <c>Data</c> dictionary is recorded, redacted key by key.</summary>
    public bool IncludeExceptionData { get; set; }

    /// <summary>
    /// Whether an audit write failure is swallowed. Off by default, which is the opposite of ABP's
    /// <c>HideErrors</c>: a security-relevant operation must not succeed without its record.
    /// </summary>
    public bool HideFailures { get; set; }

    /// <summary>Machine name recorded on entries; defaults to the environment machine name.</summary>
    public string? MachineName { get; set; }

    /// <summary>The application name actually written, resolved once from configuration or the entry assembly.</summary>
    public string ResolveApplicationName()
        => ApplicationName ?? Assembly.GetEntryAssembly()?.GetName().Name ?? "unknown";

    /// <summary>Whether a request path is excluded from auditing entirely.</summary>
    public bool IsUrlIgnored(string? path) => MatchesPrefix(path, IgnoredUrlPrefixes);

    /// <summary>Whether a request path may have its response body stored.</summary>
    public bool IsResponseIgnored(string? path) => MatchesPrefix(path, IgnoredResponsePathPrefixes);

    /// <summary>Whether a response content type is one whose body may be stored.</summary>
    public bool CapturesResponseFor(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        var mediaType = contentType.Split(';', 2)[0].Trim();
        foreach (var allowed in ResponseContentTypes)
        {
            // Exact list only: a vendor type such as application/vnd.acme.token+json is not "json" for the
            // purposes of what may be stored, and a wildcard would let any new content type through.
            if (mediaType.Equals(allowed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether an entity's column changes belong in history.</summary>
    public bool IsEntityHistoryEnabled(Type entityType)
    {
        if (EntityHistorySelectors.Count != 0)
        {
            foreach (var selector in EntityHistorySelectors)
            {
                if (selector(entityType))
                {
                    return true;
                }
            }

            return false;
        }

        foreach (var ignored in IgnoredEntityTypeNames)
        {
            if (string.Equals(entityType.Name, ignored, StringComparison.OrdinalIgnoreCase)
                || string.Equals(entityType.FullName, ignored, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether a name is treated as a credential and masked.</summary>
    /// <remarks>
    /// No lower-cased copy is made: this runs for every value that reaches an audit row, and an ordinal
    /// ignore-case search answers the same question without an allocation per name.
    /// </remarks>
    public bool IsSensitive(string propertyName)
    {
        foreach (var needle in SensitivePropertyNames)
        {
            if (propertyName.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (var needle in SensitiveParameterNames)
        {
            if (propertyName.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (var needle in BuiltinSensitiveNames)
        {
            if (propertyName.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a name is dropped: stored with its name and a null value.</summary>
    public bool IsIgnored(string? name, IReadOnlyCollection<string> ignoredNames)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        foreach (var needle in ignoredNames)
        {
            if (name.Contains(needle, StringComparison.OrdinalIgnoreCase))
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

        // The stored column holds at most 5120 characters (see AtriumAuditLogRecord.ResponseBody), so a
        // larger cap would be silently cut at the write and read as a setting that does more than it does.
        if (MaxResponseLength is < 16 or > 5120)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxResponseLength),
                MaxResponseLength,
                "Audit responses must be capped between 16 characters and 5120, the width of the stored column.");
        }

        if (MaxExceptionMessageLength is < 16 or > 8192)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxExceptionMessageLength),
                MaxExceptionMessageLength,
                "Audit exception messages must be capped between 16 and 8192 characters.");
        }

        ArgumentNullException.ThrowIfNull(ResponseContentTypes);
        ArgumentNullException.ThrowIfNull(IgnoredResponsePathPrefixes);
    }

    static bool MatchesPrefix(string? path, IEnumerable<string> prefixes)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        foreach (var prefix in prefixes)
        {
            if (!string.IsNullOrWhiteSpace(prefix) && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
