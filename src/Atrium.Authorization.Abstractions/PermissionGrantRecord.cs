using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>A stored permission decision for one resource.</summary>
/// <param name="PermissionName">Permission the record is about.</param>
/// <param name="IsGranted">
/// <see langword="true"/> grants the permission, <see langword="false"/> denies it. A denial outranks a
/// grant from another provider, so a tenant or role restriction does not need every grant edited.
/// </param>
public readonly record struct PermissionGrantRecord(string PermissionName, bool IsGranted);
