namespace Atrium.Settings;

/// <summary>One stored override.</summary>
/// <param name="Name">Setting name.</param>
/// <param name="Value">Stored text, parsed by the definition.</param>
/// <param name="TenantId">Tenant the row belongs to; null for host rows.</param>
/// <param name="UserId">Subject the row belongs to; null for tenant or host rows.</param>
public readonly record struct AtriumSettingValue(string Name, string Value, long? TenantId, string? UserId);
