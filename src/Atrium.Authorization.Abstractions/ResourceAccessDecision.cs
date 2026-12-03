using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>A resource authorization decision with a safe reason.</summary>
/// <param name="Kind">Decision.</param>
/// <param name="Reason">
/// Explanation for administrators and audit records. It must not echo secrets, and it is never returned
/// verbatim to an unauthenticated caller.
/// </param>
public readonly record struct ResourceAccessDecision(ResourceAccessDecisionKind Kind, string? Reason = null)
{
    /// <summary>No opinion.</summary>
    public static ResourceAccessDecision Undecided { get; } = new(ResourceAccessDecisionKind.Undecided);

    /// <summary>Allowed.</summary>
    public static ResourceAccessDecision Allow(string? reason = null) => new(ResourceAccessDecisionKind.Allowed, reason);

    /// <summary>Denied.</summary>
    public static ResourceAccessDecision Deny(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new ResourceAccessDecision(ResourceAccessDecisionKind.Denied, reason);
    }
}
