namespace Atrium.Settings;

/// <summary>
/// The ambient subject or tenant may not change a setting at this level.
/// </summary>
/// <remarks>
/// Distinct from a validation failure: the value is fine, the caller is not. That separation is what lets an
/// API answer 403 rather than 400, which is the difference a support conversation turns on.
/// </remarks>
public sealed class AtriumSettingScopeException(string name, AtriumSettingScope allowed)
    : AtriumSettingException(
        $"The setting '{name}' may only be changed at the {allowed} level by the host or the owning tenant.");
