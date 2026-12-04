namespace Atrium.Settings;

/// <summary>
/// Reads and writes effective setting values for the ambient tenant and subject.
/// </summary>
public interface IAtriumSettingManager
{
    /// <summary>Whether a name is declared.</summary>
    bool IsDeclared(string name);

    /// <summary>
    /// The effective text value: subject override, then tenant override, then deployment configuration,
    /// then the declared default. Undeclared names throw.
    /// </summary>
    ValueTask<string?> GetAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>The effective value parsed into <typeparamref name="T"/>.</summary>
    ValueTask<T?> GetAsync<T>(string name, T? fallback = default, CancellationToken cancellationToken = default);

    /// <summary>
    /// Everything that currently applies to this scope pair. Sensitive values are omitted unless
    /// <paramref name="includeSensitive"/> is set, which a management API must not pass through from a client.
    /// </summary>
    ValueTask<IReadOnlyList<AtriumSettingValue>> GetAllAsync(
        bool includeSensitive = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes an override at the level the ambient context occupies: a host row with no tenant, a tenant row
    /// inside a tenant. Subject rows are written only by <see cref="SetForUserAsync"/>, so an administrator
    /// setting a default does not overwrite their own preference by accident.
    /// </summary>
    ValueTask SetAsync(string name, string value, CancellationToken cancellationToken = default);

    /// <summary>Writes a subject override on behalf of a user, for a preferences screen or an administrator.</summary>
    ValueTask SetForUserAsync(string userId, string name, string value, CancellationToken cancellationToken = default);

    /// <summary>Removes the override at the level the ambient context may write.</summary>
    ValueTask DeleteAsync(string name, CancellationToken cancellationToken = default);
}
