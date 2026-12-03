namespace Atrium.MultiTenancy;

/// <summary>A tenant registration used by the configuration backed store.</summary>
public sealed class TenantDefinition
{
    /// <summary>Gets or sets the stable tenant identifier used as the data isolation key.</summary>
    public required long Id { get; init; }

    /// <summary>Gets or sets the stable tenant key used by domain and explicit selection.</summary>
    public required string Key { get; init; }

    /// <summary>Gets or sets the display name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets or sets the database routing strategy.</summary>
    public TenantStorageMode StorageMode { get; init; } = TenantStorageMode.SharedDatabase;

    /// <summary>
    /// Gets or sets the configuration key of the tenant database. Required for
    /// <see cref="TenantStorageMode.DatabasePerTenant"/>; a connection string is never a request value.
    /// </summary>
    public string? ConnectionStringName { get; init; }

    /// <summary>Gets or sets whether the tenant currently accepts traffic.</summary>
    public bool IsEnabled { get; init; } = true;

    internal TenantInfo ToTenantInfo() => new(Id, Key, Name, StorageMode, ConnectionStringName);

    internal void Validate()
    {
        if (Id <= 0)
        {
            throw new InvalidOperationException($"Tenant '{Key}' must have a positive identifier.");
        }

        if (string.IsNullOrWhiteSpace(Key))
        {
            throw new InvalidOperationException($"Tenant '{Name}' must have a non-empty key.");
        }

        if (StorageMode == TenantStorageMode.DatabasePerTenant && string.IsNullOrWhiteSpace(ConnectionStringName))
        {
            throw new InvalidOperationException(
                $"Tenant '{Key}' uses DatabasePerTenant but declares no ConnectionStringName.");
        }
    }
}

/// <summary>Maps a request host to a tenant key.</summary>
/// <param name="Host">Exact host name without port, compared case-insensitively.</param>
/// <param name="TenantKey">Tenant key resolved for that host.</param>
public sealed record TenantDomainMapping(string Host, string TenantKey)
{
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host) || Host.Contains(':', StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Domain mapping host '{Host}' must be a bare host name.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(TenantKey);
    }
}
