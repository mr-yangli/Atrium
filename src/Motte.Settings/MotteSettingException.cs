namespace Motte.Settings;

/// <summary>Base type for setting failures, so a host can map them once.</summary>
public abstract class MotteSettingException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);
