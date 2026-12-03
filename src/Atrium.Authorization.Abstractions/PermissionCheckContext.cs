using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>Inputs a permission value provider needs to decide a batch of permissions.</summary>
/// <param name="User">Authenticated subject, or <see langword="null"/> for an anonymous request.</param>
/// <param name="Tenant">Ambient tenant, or <see langword="null"/> for the host.</param>
/// <param name="RoleNames">Role names taken from the authenticated identities only.</param>
/// <param name="PermissionNames">Permissions being evaluated in this pass.</param>
public readonly record struct PermissionCheckContext(
    ICurrentUser? User,
    ICurrentTenant? Tenant,
    IReadOnlyList<string> RoleNames,
    IReadOnlyCollection<string> PermissionNames);
