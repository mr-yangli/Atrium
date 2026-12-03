namespace Atrium.MultiTenancy;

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
