namespace Motte.Settings;

/// <summary>A value was rejected by the declaration: wrong type, too long, or not an allowed choice.</summary>
public sealed class MotteSettingValidationException(string name, string message, Exception? innerException = null)
    : MotteSettingException($"{message} (setting '{name}')", innerException)
{
    /// <summary>The setting the value was rejected for.</summary>
    public string SettingName { get; } = name;
}
