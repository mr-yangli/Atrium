using System.Security.Claims;

namespace Atrium.Security;

/// <summary>Exposes the authenticated identity for the current request or execution scope.</summary>
/// <remarks>
/// Implementations must not infer identity from untrusted request data. Claims are limited to
/// authenticated identities; user profile data belongs to the identity/application layer.
/// </remarks>
public interface ICurrentUser
{
    /// <summary>Gets the stable subject identifier, or <see langword="null"/> for an anonymous user.</summary>
    string? Id { get; }

    /// <summary>Gets the principal's user-name claim, if available.</summary>
    string? UserName { get; }

    /// <summary>Gets whether at least one authenticated identity is present.</summary>
    bool IsAuthenticated { get; }

    /// <summary>Gets claims from authenticated identities only.</summary>
    IEnumerable<Claim> Claims { get; }

    /// <summary>Checks whether an authenticated identity has the specified role.</summary>
    bool IsInRole(string role);

    /// <summary>Returns the first authenticated claim value with the given type.</summary>
    string? FindClaim(string claimType);

    /// <summary>Checks whether an authenticated claim with the given type and optional value exists.</summary>
    bool HasClaim(string claimType, string? value = null);
}
