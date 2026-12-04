namespace Atrium.Settings;

/// <summary>
/// Collects the declarations from every provider once, at construction.
/// </summary>
/// <remarks>
/// A duplicate name fails here, at startup, rather than producing a setting whose meaning depends on which
/// provider happened to run last.
/// </remarks>
public sealed class AtriumSettingDefinitionManager : IAtriumSettingDefinitionManager
{
    readonly Dictionary<string, AtriumSettingDefinition> _definitions;

    /// <summary>Collects declarations from every provider, failing at construction on a duplicate name.</summary>
    public AtriumSettingDefinitionManager(IEnumerable<IAtriumSettingDefinitionProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);

        var context = new AtriumSettingDefinitionContext();
        foreach (var provider in providers)
        {
            provider.Configure(context);
        }

        _definitions = new Dictionary<string, AtriumSettingDefinition>(StringComparer.Ordinal);
        foreach (var definition in context.Definitions)
        {
            _definitions[definition.Name] = definition;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<AtriumSettingDefinition> GetAll() => [.. _definitions.Values];

    /// <inheritdoc />
    public AtriumSettingDefinition? GetOrNull(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _definitions.TryGetValue(name, out var definition) ? definition : null;
    }

    /// <inheritdoc />
    public AtriumSettingDefinition Get(string name) => GetOrNull(name) ?? throw new AtriumSettingNotFoundException(name);
}
