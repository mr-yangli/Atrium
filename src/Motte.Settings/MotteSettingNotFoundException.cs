namespace Motte.Settings;

/// <summary>A setting was read or written by a name that was never declared.</summary>
public sealed class MotteSettingNotFoundException(string name)
    : MotteSettingException($"The setting '{name}' is not declared. Add it to an {nameof(IMotteSettingDefinitionProvider)}.");
