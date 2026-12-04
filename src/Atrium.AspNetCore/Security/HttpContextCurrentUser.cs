using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Atrium.Security;

namespace Atrium.AspNetCore.Security;

/// <summary>Reads the current user from authenticated identities on the active HTTP request.</summary>
/// <remarks>
/// A flow without an authenticated HTTP principal falls back to the execution principal that host code
/// declared, which is how background work and seed runs carry a subject. Neither path reads request
/// headers, so a client cannot name the user it wants to be treated as.
/// </remarks>
public sealed class HttpContextCurrentUser : ICurrentUser
{
    static readonly IReadOnlyList<ClaimsIdentity> NoIdentities = [];

    readonly IHttpContextAccessor _httpContextAccessor;
    readonly IAtriumExecutionContext _executionContext;

    /// <summary>Creates the current-user reader.</summary>
    public HttpContextCurrentUser(IHttpContextAccessor httpContextAccessor, IAtriumExecutionContext executionContext)
    {
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        _executionContext = executionContext ?? throw new ArgumentNullException(nameof(executionContext));
    }

    /// <summary>Subject identifier from the name-identifier or <c>sub</c> claim, or null for an anonymous request.</summary>
    public string? Id
        => FindClaim(ClaimTypes.NameIdentifier)
            ?? FindClaim("sub");

    /// <summary>Display name from the identity name or the <c>name</c>/<c>preferred_username</c> claim.</summary>
    public string? UserName
        => AuthenticatedIdentities()
            .Select(static identity => identity.Name)
            .FirstOrDefault(static name => !string.IsNullOrWhiteSpace(name))
            ?? FindClaim(ClaimTypes.Name)
            ?? FindClaim("preferred_username");

    /// <inheritdoc />
    public bool IsAuthenticated => AuthenticatedIdentities().Count > 0;

    /// <summary>Claims of every authenticated identity; an anonymous request yields none.</summary>
    public IEnumerable<Claim> Claims
    {
        get
        {
            foreach (var identity in AuthenticatedIdentities())
            {
                foreach (var claim in identity.Claims)
                {
                    yield return claim;
                }
            }
        }
    }

    /// <inheritdoc />
    public bool IsInRole(string role)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        foreach (var identity in AuthenticatedIdentities())
        {
            foreach (var claim in identity.FindAll(identity.RoleClaimType))
            {
                if (string.Equals(claim.Value, role, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <inheritdoc />
    public string? FindClaim(string claimType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimType);
        foreach (var identity in AuthenticatedIdentities())
        {
            var claim = identity.FindFirst(claimType);
            if (claim is not null)
            {
                return claim.Value;
            }
        }

        return null;
    }

    /// <inheritdoc />
    public bool HasClaim(string claimType, string? value = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimType);
        foreach (var identity in AuthenticatedIdentities())
        {
            foreach (var claim in identity.FindAll(claimType))
            {
                if (value is null || string.Equals(claim.Value, value, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    IReadOnlyList<ClaimsIdentity> AuthenticatedIdentities()
    {
        var principal = _httpContextAccessor.HttpContext?.User;
        if (principal is not null)
        {
            List<ClaimsIdentity>? authenticated = null;
            foreach (var identity in principal.Identities)
            {
                if (identity.IsAuthenticated)
                {
                    (authenticated ??= []).Add(identity);
                }
            }

            if (authenticated is not null)
            {
                return authenticated;
            }
        }

        return _executionContext.Principal is { } execution
            ? [execution.ToIdentity()]
            : NoIdentities;
    }
}
