namespace Atrium.Settings;

/// <summary>A value was rejected by the declaration: wrong type, too long, or not an allowed choice.</summary>
public sealed class AtriumSettingValidationException(string name, string message, Exception? innerException = null)
    : AtriumSettingException($"{message} (setting '{name}')", innerException)
{
    /// <summary>The setting the value was rejected for.</summary>
    public string SettingName { get; } = name;
}
