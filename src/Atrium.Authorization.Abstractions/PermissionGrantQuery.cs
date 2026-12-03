using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>Lookup for stored grants.</summary>
/// <param name="TenantId">Tenant scope, or <see langword="null"/> for host-wide records.</param>
/// <param name="ProviderName">Provider being consulted, such as <c>R</c> for roles.</param>
/// <param name="ResourceIds">Subjects of the grants, such as role names or user identifiers.</param>
/// <param name="PermissionNames">Permissions the caller needs, so a store can fetch a bounded set.</param>
public readonly record struct PermissionGrantQuery(
    long? TenantId,
    string ProviderName,
    IReadOnlyCollection<string> ResourceIds,
    IReadOnlyCollection<string> PermissionNames);
