namespace Atrium.Settings;

/// <summary>
/// Persists setting overrides. Rows exist only where something overrode a declaration, so the default value
/// never has to be written for every tenant.
/// </summary>
public interface IAtriumSettingStore
{
    /// <summary>Reads one stored value for a scope pair, or null when nothing overrides there.</summary>
    /// <param name="name">Setting name.</param>
    /// <param name="tenantId">Tenant row to read; null reads host rows.</param>
    /// <param name="userId">Subject row to read; null reads tenant or host rows.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    ValueTask<string?> GetAsync(string name, long? tenantId, string? userId, CancellationToken cancellationToken = default);

    /// <summary>Reads every stored value that could apply to this scope pair.</summary>
    ValueTask<IReadOnlyList<AtriumSettingValue>> GetAllAsync(
        long? tenantId,
        string? userId,
        CancellationToken cancellationToken = default);

    /// <summary>Writes a value for a scope pair, replacing any previous one.</summary>
    ValueTask SetAsync(string name, string value, long? tenantId, string? userId, CancellationToken cancellationToken = default);

    /// <summary>Removes an override, so the value falls back to the level above.</summary>
    ValueTask DeleteAsync(string name, long? tenantId, string? userId, CancellationToken cancellationToken = default);
}
