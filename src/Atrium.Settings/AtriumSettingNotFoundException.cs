namespace Atrium.Settings;

/// <summary>A setting was read or written by a name that was never declared.</summary>
public sealed class AtriumSettingNotFoundException(string name)
    : AtriumSettingException($"The setting '{name}' is not declared. Add it to an {nameof(IAtriumSettingDefinitionProvider)}.");
