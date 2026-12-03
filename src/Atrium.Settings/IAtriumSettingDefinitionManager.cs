namespace Atrium.Settings;

/// <summary>Reads setting declarations. Definitions are fixed after startup.</summary>
public interface IAtriumSettingDefinitionManager
{
    /// <summary>Every declared setting.</summary>
    IReadOnlyList<AtriumSettingDefinition> GetAll();

    /// <summary>Looks a declaration up by name.</summary>
    AtriumSettingDefinition? GetOrNull(string name);

    /// <summary>Looks a declaration up, throwing when it was never declared.</summary>
    AtriumSettingDefinition Get(string name);
}
