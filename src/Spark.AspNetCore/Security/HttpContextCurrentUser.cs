using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Spark.Security;

namespace Spark.AspNetCore.Security;

/// <summary>Reads the current user from authenticated identities on the active HTTP request.</summary>
public sealed class HttpContextCurrentUser(IHttpContextAccessor httpContextAccessor) : ICurrentUser
{
    private static readonly IEnumerable<Claim> EmptyClaims = Array.Empty<Claim>();

    private readonly IHttpContextAccessor accessor = httpContextAccessor
        ?? throw new ArgumentNullException(nameof(httpContextAccessor));

    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    public string? Id
        => FindClaim(ClaimTypes.NameIdentifier)
            ?? FindClaim("sub");

    public string? UserName
        => AuthenticatedIdentities()
            .Select(static identity => identity.Name)
            .FirstOrDefault(static name => !string.IsNullOrWhiteSpace(name))
            ?? FindClaim(ClaimTypes.Name)
            ?? FindClaim("preferred_username");

    public bool IsAuthenticated => AuthenticatedIdentities().Any();

    public IEnumerable<Claim> Claims
        => Principal is null
            ? EmptyClaims
            : AuthenticatedIdentities().SelectMany(static identity => identity.Claims);

    public bool IsInRole(string role)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        return AuthenticatedIdentities().Any(identity => identity.HasClaim(identity.RoleClaimType, role));
    }

    public string? FindClaim(string claimType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimType);
        return AuthenticatedIdentities()
            .SelectMany(static identity => identity.Claims)
            .FirstOrDefault(claim => string.Equals(claim.Type, claimType, StringComparison.Ordinal))
            ?.Value;
    }

    public bool HasClaim(string claimType, string? value = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimType);
        return AuthenticatedIdentities()
            .SelectMany(static identity => identity.Claims)
            .Any(claim => string.Equals(claim.Type, claimType, StringComparison.Ordinal)
                && (value is null || string.Equals(claim.Value, value, StringComparison.Ordinal)));
    }

    private IEnumerable<ClaimsIdentity> AuthenticatedIdentities()
        => Principal?.Identities.Where(static identity => identity.IsAuthenticated)
            ?? Enumerable.Empty<ClaimsIdentity>();
}
