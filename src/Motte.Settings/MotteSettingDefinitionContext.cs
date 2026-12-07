namespace Motte.Settings;

/// <summary>The list a definition provider adds to.</summary>
public sealed class MotteSettingDefinitionContext
{
    readonly Dictionary<string, MotteSettingDefinition> _definitions = new(StringComparer.Ordinal);

    /// <summary>Every definition contributed so far, in contribution order.</summary>
    public IReadOnlyCollection<MotteSettingDefinition> Definitions => _definitions.Values;

    /// <summary>Adds a definition. A duplicate name is a bug, not a last-write-wins.</summary>
    public MotteSettingDefinitionContext Add(MotteSettingDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Name);
        // Compared case-insensitively on purpose: MySQL and OceanBase default to a case-insensitive
        // collation, so two names differing only in casing would fold into one row and the loser of the
        // pair would silently never apply.
        if (_definitions.Keys.Any(existing => string.Equals(existing, definition.Name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                $"The setting '{definition.Name}' is declared more than once. Names must be unique across providers.");
        }

        _definitions[definition.Name] = definition;
        return this;
    }

    /// <summary>Adds definitions, replacing a declaration a host deliberately overrides.</summary>
    public MotteSettingDefinitionContext AddOrUpdate(MotteSettingDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _definitions[definition.Name] = definition;
        return this;
    }

    /// <summary>Finds a definition by name.</summary>
    public MotteSettingDefinition? GetOrNull(string name)
        => _definitions.TryGetValue(name, out var definition) ? definition : null;

    /// <summary>Removes a contributed definition, for a host that does not want a module's setting at all.</summary>
    public bool Remove(string name) => _definitions.Remove(name);
}
