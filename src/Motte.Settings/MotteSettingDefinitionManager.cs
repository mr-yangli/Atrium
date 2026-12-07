namespace Motte.Settings;

/// <summary>
/// Collects the declarations from every provider once, at construction.
/// </summary>
/// <remarks>
/// A duplicate name fails here, at startup, rather than producing a setting whose meaning depends on which
/// provider happened to run last.
/// </remarks>
public sealed class MotteSettingDefinitionManager : IMotteSettingDefinitionManager
{
    readonly Dictionary<string, MotteSettingDefinition> _definitions;

    /// <summary>Collects declarations from every provider, failing at construction on a duplicate name.</summary>
    public MotteSettingDefinitionManager(IEnumerable<IMotteSettingDefinitionProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);

        var context = new MotteSettingDefinitionContext();
        foreach (var provider in providers)
        {
            provider.Configure(context);
        }

        _definitions = new Dictionary<string, MotteSettingDefinition>(StringComparer.Ordinal);
        foreach (var definition in context.Definitions)
        {
            _definitions[definition.Name] = definition;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<MotteSettingDefinition> GetAll() => [.. _definitions.Values];

    /// <inheritdoc />
    public MotteSettingDefinition? GetOrNull(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _definitions.TryGetValue(name, out var definition) ? definition : null;
    }

    /// <inheritdoc />
    public MotteSettingDefinition Get(string name) => GetOrNull(name) ?? throw new MotteSettingNotFoundException(name);
}
