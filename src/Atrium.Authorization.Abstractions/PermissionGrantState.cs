using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>Result of one permission value provider's opinion.</summary>
public enum PermissionGrantState
{
    /// <summary>The provider has no knowledge of this permission; the next provider decides.</summary>
    Undecided = 0,

    /// <summary>The provider grants the permission.</summary>
    Granted = 1,

    /// <summary>
    /// The provider denies the permission. A denial wins over grants from other providers, so a role or
    /// tenant restriction can override a permissive grant without editing every grant record.
    /// </summary>
    Denied = 2,
}
