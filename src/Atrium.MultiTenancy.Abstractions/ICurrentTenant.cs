namespace Atrium.MultiTenancy;

/// <summary>Isolates data for one tenant, or for the host when no tenant is selected.</summary>
/// <remarks>
/// The ambient tenant is immutable for the current execution flow. Background work must enter an
/// explicit tenant scope instead of inheriting the tenant of a previous request.
/// </remarks>
public interface ICurrentTenant
{
    /// <summary>Gets whether a tenant, rather than the host, is selected.</summary>
    bool IsAvailable { get; }

    /// <summary>Gets the selected tenant identifier, or <see langword="null"/> for the host.</summary>
    long? Id { get; }

    /// <summary>Gets the stable tenant key used by resolution, if a tenant is selected.</summary>
    string? Key { get; }

    /// <summary>Gets the tenant display name, if a tenant is selected.</summary>
    string? Name { get; }

    /// <summary>Gets the selected tenant, or <see langword="null"/> for the host.</summary>
    TenantInfo? Tenant { get; }

    /// <summary>
    /// Selects a tenant for the remainder of the current execution flow and restores the previous
    /// value when the returned scope is disposed.
    /// </summary>
    /// <remarks>
    /// The method is deliberately synchronous so the write lands in the calling flow: an
    /// <see cref="AsyncLocal{T}"/> assignment made after an await inside an async callee does not
    /// become visible to that callee's caller. Keep the returned scope in the same flow that performs
    /// the work, normally with a <c>using</c> statement.
    /// </remarks>
    IDisposable Change(TenantInfo? tenant);

    /// <summary>
    /// Selects a tenant by identifier for the remainder of the current execution flow. Key and name
    /// are left empty unless supplied, and the resulting record carries no storage mode, so database
    /// routing must read the tenant store rather than this ambient value.
    /// </summary>
    IDisposable Change(long? tenantId, string? key = null, string? name = null);
}
