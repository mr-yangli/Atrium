namespace Atrium.Settings;

/// <summary>
/// A declared setting. Undeclared names are errors rather than free-form keys, so a typo fails at the call
/// site instead of silently storing a value nothing reads.
/// </summary>
public sealed class AtriumSettingDefinition
{
    /// <summary>Stable key, namespaced by group (for example <c>Trading.LimitPerOrder</c>).</summary>
    public required string Name { get; init; }

    /// <summary>Grouping used by management screens; settings are still addressed by full name.</summary>
    public string Group { get; init; } = AtriumSettingGroup.Default;

    /// <summary>CLR type the value is parsed into. <see cref="string"/> when not declared.</summary>
    public Type ValueType { get; init; } = typeof(string);

    /// <summary>Value used when no level above has one. Never null for a required setting.</summary>
    public string? DefaultValue { get; init; }

    /// <summary>Deepest level allowed to change the value.</summary>
    public AtriumSettingScope Scope { get; init; } = AtriumSettingScope.Host;

    /// <summary>
    /// Sensitive settings are readable by the application at their effective value but are excluded from
    /// listing APIs and from client-visible payloads.
    /// </summary>
    public bool IsSensitive { get; init; }

    /// <summary>Whether a management API may return this setting to a browser at all.</summary>
    public bool IsVisibleToClients { get; init; } = true;

    /// <summary>When non-empty, the only accepted values, compared as stored text.</summary>
    public IReadOnlyList<string> AllowedValues { get; init; } = [];

    /// <summary>Upper bound on the stored text length, so one setting cannot hold a document.</summary>
    public int MaxLength { get; init; } = 4096;

    /// <summary>Parses stored text into the declared type.</summary>
    public object? Parse(string? value) => ParseAs(value, ValueType);

    /// <summary>
    /// Parses stored text into an arbitrary target type. A reader asking for <c>T</c> gets <c>T</c>, even
    /// when the declaration only names a type for validation at write time.
    /// </summary>
    public object? ParseAs(string? value, Type target)
    {
        if (value is null)
        {
            return target.IsValueType && Nullable.GetUnderlyingType(target) is null
                ? Activator.CreateInstance(target)
                : null;
        }

        var underlying = Nullable.GetUnderlyingType(target) ?? target;
        if (underlying == typeof(string))
        {
            return value;
        }

        if (underlying.IsEnum)
        {
            // Stored text is what an operator typed, so casing is not the gate. AllowedValues is.
            return Enum.Parse(underlying, value, ignoreCase: true);
        }

        if (underlying == typeof(Guid))
        {
            return Guid.Parse(value);
        }

        if (underlying == typeof(TimeSpan))
        {
            return TimeSpan.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        }

        return System.Convert.ChangeType(value, underlying, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Rejects a value the definition cannot hold, before anything is written.</summary>
    public void Validate(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > MaxLength)
        {
            throw new AtriumSettingValidationException(
                Name, $"The value exceeds the {MaxLength} character limit declared for '{Name}'.");
        }

        if (AllowedValues.Count > 0 && !AllowedValues.Contains(value, StringComparer.Ordinal))
        {
            throw new AtriumSettingValidationException(
                Name, $"'{value}' is not one of the allowed values for '{Name}'.");
        }

        try
        {
            _ = Parse(value);
        }
        catch (Exception exception) when (exception is FormatException or InvalidCastException or OverflowException
                                          or ArgumentException)
        {
            throw new AtriumSettingValidationException(
                Name,
                $"'{value}' cannot be read as {ValueType.Name} for setting '{Name}'.",
                exception);
        }
    }
}
