using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Motte.Security;

namespace Motte.AspNetCore.Security;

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
    readonly IMotteExecutionContext _executionContext;

    /// <summary>Creates the current-user reader.</summary>
    public HttpContextCurrentUser(IHttpContextAccessor httpContextAccessor, IMotteExecutionContext executionContext)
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

    /// <summary>
    /// The authenticated identities of the current request principal, or of the execution principal when
    /// the request is anonymous.
    /// </summary>
    /// <remarks>
    /// Cached per principal. Identity facts are read many times per request (every audited column stamps
    /// the subject, every permission check reads roles), and collecting the authenticated identities built
    /// a new list on each read. The cache is keyed on the request principal object, its identity count, and
    /// the execution principal: a request replaces its principal by assignment, multi-scheme authentication
    /// can append an identity to the same object, and a host-declared execution principal comes and goes
    /// inside one request. Keying on the request alone pinned whichever subject was in force at the first
    /// read for the rest of the scope, so a job's identity kept answering permission checks and stamping
    /// audit columns after its own scope had ended. Claims added to an existing identity stay visible
    /// because the instances are shared.
    /// </remarks>
    IReadOnlyList<ClaimsIdentity> AuthenticatedIdentities()
    {
        var principal = _httpContextAccessor.HttpContext?.User;
        var executionIdentity = _executionContext.Identity;
        if (_resolved
            && ReferenceEquals(principal, _cachedPrincipal)
            && ReferenceEquals(executionIdentity, _cachedExecutionIdentity)
            && (principal is null || principal.Identities.Count() == _cachedIdentityCount))
        {
            return _cachedIdentities;
        }

        _resolved = true;
        _cachedPrincipal = principal;
        _cachedExecutionIdentity = executionIdentity;
        _cachedIdentityCount = principal?.Identities.Count() ?? 0;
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
                _cachedIdentities = authenticated;
                return authenticated;
            }
        }

        // No authenticated request identity: the execution principal host code declared stands in, and its
        // one-element list is built when that principal changes rather than on every read — a request that
        // replaces its User many times must not rebuild a list for a principal that never moved.
        if (!ReferenceEquals(executionIdentity, _executionIdentitiesFor))
        {
            _executionIdentitiesFor = executionIdentity;
            _executionIdentities = executionIdentity is null ? NoIdentities : [executionIdentity];
        }

        _cachedIdentities = _executionIdentities;
        return _executionIdentities;
    }

    bool _resolved;
    ClaimsPrincipal? _cachedPrincipal;
    int _cachedIdentityCount;
    IReadOnlyList<ClaimsIdentity> _cachedIdentities = NoIdentities;
    ClaimsIdentity? _cachedExecutionIdentity;
    ClaimsIdentity? _executionIdentitiesFor;
    IReadOnlyList<ClaimsIdentity> _executionIdentities = NoIdentities;
}
