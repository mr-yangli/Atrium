namespace Motte.Settings;

/// <summary>Reads setting declarations. Definitions are fixed after startup.</summary>
public interface IMotteSettingDefinitionManager
{
    /// <summary>Every declared setting.</summary>
    IReadOnlyList<MotteSettingDefinition> GetAll();

    /// <summary>Looks a declaration up by name.</summary>
    MotteSettingDefinition? GetOrNull(string name);

    /// <summary>Looks a declaration up, throwing when it was never declared.</summary>
    MotteSettingDefinition Get(string name);
}
