using System.Security.Claims;

namespace Atrium.Security;

/// <summary>
/// Current user for flows without an HTTP principal: anonymous unless host code set an execution
/// principal for this flow.
/// </summary>
/// <remarks>
/// A job that forgets to declare its principal reads as anonymous and therefore fails closed on
/// authorization, rather than continuing as whoever enqueued it.
/// </remarks>
internal sealed class AmbientCurrentUser(IAtriumExecutionContext executionContext) : ICurrentUser
{
    static readonly ClaimsIdentity AnonymousIdentity = new();

    /// <inheritdoc />
    public string? Id => FindClaim(ClaimTypes.NameIdentifier);

    /// <inheritdoc />
    public string? UserName => FindClaim(ClaimTypes.Name);

    /// <inheritdoc />
    public bool IsAuthenticated => executionContext.Principal is not null;

    /// <inheritdoc />
    public IEnumerable<Claim> Claims => executionContext.Identity?.Claims ?? [];

    /// <inheritdoc />
    public bool IsInRole(string role)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        return HasClaim(ClaimTypes.Role, role);
    }

    /// <inheritdoc />
    public string? FindClaim(string claimType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimType);
        var identity = executionContext.Identity ?? AnonymousIdentity;
        return identity.FindFirst(claimType)?.Value;
    }

    /// <inheritdoc />
    public bool HasClaim(string claimType, string? value = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimType);
        var identity = executionContext.Identity ?? AnonymousIdentity;
        foreach (var claim in identity.FindAll(claimType))
        {
            if (value is null || string.Equals(claim.Value, value, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
