namespace Atrium.Settings;

/// <summary>Deepest level that may change a setting.</summary>
/// <remarks>
/// The scope is a ceiling, not a target: a <see cref="Tenant"/> setting may still be overridden by the host,
/// while a <see cref="User"/> setting is the only kind a subject can change for themselves. Anything narrower
/// than the ceiling is rejected before it reaches storage, so a user cannot win an argument with a tenant
/// policy by writing a row.
/// </remarks>
public enum AtriumSettingScope
{
    /// <summary>Only the host may change it. Tenants and users read the effective value.</summary>
    Host = 0,

    /// <summary>The host and the owning tenant may change it.</summary>
    Tenant = 1,

    /// <summary>Every authenticated subject may change it for themselves.</summary>
    User = 2,
}
