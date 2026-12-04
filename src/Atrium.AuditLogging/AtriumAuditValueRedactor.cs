using System.Collections;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Atrium.AuditLogging;

/// <inheritdoc />
public sealed class AtriumAuditValueRedactor : IAtriumAuditValueRedactor
{
    const string Masked = "***";
    const string Unreadable = "<unreadable>";
    const int MaxDepth = 4;
    const int MaxMembers = 64;
    const int MaxItems = 32;

    readonly AtriumAuditLoggingOptions _options;

    /// <summary>Creates a redactor for one configured policy.</summary>
    public AtriumAuditValueRedactor(IOptions<AtriumAuditLoggingOptions> options)
    {
        _options = options.Value;
        // The module also validates on start, but a redactor can be built directly, and a cap shorter than
        // the digest would make different long values summarize identically.
        _options.Validate();
    }

    /// <inheritdoc />
    public string? Describe(object? value, string propertyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        if (value is null)
        {
            return null;
        }

        if (IsDropped(propertyName))
        {
            return null;
        }

        if (_options.IsSensitive(propertyName))
        {
            return Masked;
        }

        return value switch
        {
            string text => Summarize(text, _options.MaxValueLength),
            byte[] bytes => Hash(bytes),
            ReadOnlyMemory<byte> memory => Hash(memory.Span),
            IEnumerable sequence => ToJson(sequence, _options.MaxValueLength),
            _ => Summarize(Format(value), _options.MaxValueLength),
        };
    }

    /// <inheritdoc />
    public string? ToJson(object? value, int? maxLength = null)
    {
        if (value is null)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteValue(writer, value, depth: 0, []);
        }

        return SummarizeText(
            Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length),
            maxLength ?? 4096);
    }

    /// <inheritdoc />
    public string? SummarizeText(string? value, int maxLength)
        => value is null
            ? null
            : value.Length <= maxLength ? value : Summarize(value, maxLength);

    bool IsDropped(string name)
        => _options.IsIgnored(name, _options.IgnoredPropertyNames)
        || _options.IsIgnored(name, _options.IgnoredParameterNames);

    void WriteValue(Utf8JsonWriter writer, object? value, int depth, HashSet<object> active)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                return;
            case string text:
                writer.WriteStringValue(Summarize(text, _options.MaxValueLength));
                return;
            case bool flag:
                writer.WriteBooleanValue(flag);
                return;
            case byte[] bytes:
                writer.WriteStringValue(Hash(bytes));
                return;
            case ReadOnlyMemory<byte> memory:
                writer.WriteStringValue(Hash(memory.Span));
                return;
            case byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal:
                // Numbers stay JSON values so a query can read them without parsing a string.
                writer.WriteRawValue(Format(value), skipInputValidation: true);
                return;
        }

        if (depth >= MaxDepth)
        {
            writer.WriteStringValue(Summarize(Format(value), _options.MaxValueLength));
            return;
        }

        if (value is JsonElement element)
        {
            // A captured response body arrives as JSON, and the same name rules have to apply to it or the
            // redactor would only be guarding entity columns.
            WriteJson(writer, element, depth, active);
            return;
        }

        if (value is IDictionary dictionary)
        {
            WriteDictionary(writer, dictionary, depth, active);
            return;
        }

        if (value is IEnumerable sequence)
        {
            writer.WriteStartArray();
            foreach (var item in Limit(sequence))
            {
                WriteValue(writer, item, depth + 1, active);
            }

            writer.WriteEndArray();
            return;
        }

        if (value is DateTime or DateTimeOffset or DateOnly or TimeOnly or Guid or Enum)
        {
            writer.WriteStringValue(Format(value));
            return;
        }

        WriteObject(writer, value, depth, active);
    }

    void WriteDictionary(Utf8JsonWriter writer, IDictionary dictionary, int depth, HashSet<object> active)
    {
        writer.WriteStartObject();
        var count = 0;
        foreach (DictionaryEntry entry in dictionary)
        {
            if (++count > MaxMembers)
            {
                break;
            }

            WriteMember(writer, entry.Key?.ToString() ?? "null", entry.Value, depth + 1, active);
        }

        writer.WriteEndObject();
    }

    void WriteJson(Utf8JsonWriter writer, JsonElement element, int depth, HashSet<object> active)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Undefined or JsonValueKind.Null:
                writer.WriteNullValue();
                return;
            case JsonValueKind.True or JsonValueKind.False:
                writer.WriteBooleanValue(element.GetBoolean());
                return;
            case JsonValueKind.Number:
                writer.WriteRawValue(element.GetRawText(), skipInputValidation: true);
                return;
            case JsonValueKind.String:
                writer.WriteStringValue(Summarize(element.GetString() ?? string.Empty, _options.MaxValueLength));
                return;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                var items = 0;
                foreach (var item in element.EnumerateArray())
                {
                    if (++items > MaxItems)
                    {
                        break;
                    }

                    WriteJson(writer, item, depth + 1, active);
                }

                writer.WriteEndArray();
                return;
            default:
                if (depth >= MaxDepth)
                {
                    writer.WriteStringValue(Summarize(element.GetRawText(), _options.MaxValueLength));
                    return;
                }

                writer.WriteStartObject();
                var members = 0;
                foreach (var property in element.EnumerateObject())
                {
                    if (++members > MaxMembers)
                    {
                        break;
                    }

                    WriteMember(writer, property.Name, property.Value, depth + 1, active);
                }

                writer.WriteEndObject();
                return;
        }
    }

    void WriteObject(Utf8JsonWriter writer, object value, int depth, HashSet<object> active)
    {
        // Self-referencing graphs (parent plus children) would otherwise recurse until the writer throws.
        if (!active.Add(value))
        {
            writer.WriteStringValue(Summarize(Format(value), _options.MaxValueLength));
            return;
        }

        writer.WriteStartObject();
        foreach (var property in ReadableProperties(value.GetType()))
        {
            if (property.GetCustomAttribute<DisableAtriumAuditingAttribute>() is not null)
            {
                writer.WriteNull(property.Name);
                continue;
            }

            WriteMember(writer, property.Name, Read(value, property), depth + 1, active);
        }

        writer.WriteEndObject();
        active.Remove(value);
    }

    void WriteMember(Utf8JsonWriter writer, string name, object? value, int depth, HashSet<object> active)
    {
        // Every member of an object is written as name then value, so the value helpers never name anything.
        writer.WritePropertyName(name);
        if (IsDropped(name))
        {
            // The name stays so a reviewer still sees the field existed; only the value is dropped.
            writer.WriteNullValue();
            return;
        }

        if (_options.IsSensitive(name))
        {
            writer.WriteStringValue(Masked);
            return;
        }

        WriteValue(writer, value, depth, active);
    }

    object? Read(object owner, PropertyInfo property)
    {
        try
        {
            return property.GetValue(owner);
        }
        catch (TargetInvocationException)
        {
            // A property that throws must not take the audit record down with it.
            return Unreadable;
        }
    }

    static IEnumerable Limit(IEnumerable sequence)
    {
        var count = 0;
        foreach (var item in sequence)
        {
            if (++count > MaxItems)
            {
                break;
            }

            yield return item;
        }
    }

    static PropertyInfo[] ReadableProperties(Type type)
    {
        var readable = new List<PropertyInfo>(MaxMembers);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length != 0)
            {
                continue;
            }

            readable.Add(property);
            if (readable.Count == MaxMembers)
            {
                break;
            }
        }

        return [.. readable];
    }

    string Format(object value)
        => value is IFormattable formattable
            ? formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture)
            : value.ToString() ?? value.GetType().Name;

    string Summarize(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        // Truncation alone would hide that two long values differ, so the digest keeps them comparable.
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{value[..maxLength]}…({Sha(value)})");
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
        var digest = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return $"sha256:{Convert.ToHexString(digest.AsSpan(0, 8)).ToLowerInvariant()}";
    }
}
