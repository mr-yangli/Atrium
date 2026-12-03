using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>How an evaluator answered for one resource.</summary>
public enum ResourceAccessDecisionKind
{
    /// <summary>This evaluator has no opinion; the next one decides.</summary>
    Undecided = 0,

    /// <summary>Access to this resource is allowed.</summary>
    Allowed = 1,

    /// <summary>Access to this resource is denied, regardless of broader permissions.</summary>
    Denied = 2,
}
