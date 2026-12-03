namespace Atrium.Settings;

/// <summary>Well known setting groups. Groups are a presentation concern; names stay fully qualified.</summary>
public static class AtriumSettingGroup
{
    /// <summary>Group used when a definition declares none.</summary>
    public const string Default = "Default";

    /// <summary>Host level operational settings (mail relay endpoints, external service identities).</summary>
    public const string System = "System";

    /// <summary>Per tenant business rules.</summary>
    public const string Tenant = "Tenant";

    /// <summary>Per subject preferences.</summary>
    public const string User = "User";
}
