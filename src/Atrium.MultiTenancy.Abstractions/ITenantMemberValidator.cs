namespace Atrium.MultiTenancy;

/// <summary>
/// Checks whether an authenticated subject may act inside a tenant selected from untrusted input.
/// </summary>
/// <remarks>
/// Implementations live in the identity layer, which owns the authoritative user record. A
/// <see langword="null"/> user identifier means the request is anonymous and must not gain a tenant.
/// </remarks>
public interface ITenantMemberValidator
{
    /// <summary>Validates that the subject belongs to the specified tenant.</summary>
    ValueTask<bool> IsMemberAsync(string? userId, long tenantId, CancellationToken cancellationToken);
}
