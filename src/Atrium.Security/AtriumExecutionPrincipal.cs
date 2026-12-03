using System.Security.Claims;

namespace Atrium.Security;

/// <summary>
/// An execution principal supplied by the host instead of an HTTP authenticated identity.
/// </summary>
/// <remarks>
/// Background work has no request principal, and it must not inherit the ambient user of whichever
/// request happened to enqueue it. A job, consumer, or seed run therefore states who it acts as, and that
/// choice is visible to authorization and audit paths in the same flow.
/// </remarks>
/// <param name="UserId">Stable subject identifier, such as a user id or a named system principal.</param>
/// <param name="UserName">Display name used in audit records.</param>
/// <param name="RoleNames">Roles attributed to the principal for role based checks.</param>
/// <param name="Claims">Additional claims, such as the tenant the work belongs to.</param>
public readonly record struct AtriumExecutionPrincipal(
    string UserId,
    string? UserName = null,
    IReadOnlyList<string>? RoleNames = null,
    IReadOnlyDictionary<string, string>? Claims = null)
{
    /// <summary>Creates a system principal with a recognizable identifier.</summary>
    public static AtriumExecutionPrincipal System(string systemName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(systemName);
        return new AtriumExecutionPrincipal(systemName, systemName);
    }

    /// <summary>Converts the principal into a claims identity for standard authorization handlers.</summary>
    public ClaimsIdentity ToIdentity()
    {
        var identity = new ClaimsIdentity(
            AtriumSecurityConstants.AuthenticationType,
            ClaimTypes.Name,
            ClaimTypes.Role);
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, UserId));
        if (UserName is not null)
        {
            identity.AddClaim(new Claim(ClaimTypes.Name, UserName));
        }

        foreach (var role in RoleNames ?? [])
        {
            identity.AddClaim(new Claim(ClaimTypes.Role, role));
        }

        if (Claims is { } claims)
        {
            foreach (var claim in claims)
            {
                identity.AddClaim(new Claim(claim.Key, claim.Value));
            }
        }

        return identity;
    }
}

/// <summary>Names shared by the security abstractions.</summary>
public static class AtriumSecurityConstants
{
    /// <summary>Authentication type recorded for a framework supplied execution principal.</summary>
    public const string AuthenticationType = "Atrium.Execution";
}

/// <summary>Holds the execution principal for the current flow.</summary>
public interface IAtriumExecutionContext
{
    /// <summary>Gets the principal set by trusted host code, or <see langword="null"/> in a normal request.</summary>
    AtriumExecutionPrincipal? Principal { get; }

    /// <summary>
    /// Sets the principal for the remainder of the current flow and restores the previous value on
    /// dispose. Synchronous by design, for the same reason as tenant scopes.
    /// </summary>
    IDisposable Set(AtriumExecutionPrincipal? principal);
}
