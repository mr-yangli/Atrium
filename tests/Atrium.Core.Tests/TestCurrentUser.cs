using System.Security.Claims;
using Atrium.Security;

namespace Atrium.Core.Tests;

/// <summary>Programmable current-user stand-in for security, authorization, and tenancy tests.</summary>
sealed class TestCurrentUser(
    string? id = null,
    string? userName = null,
    IReadOnlyDictionary<string, string>? claims = null,
    IReadOnlyCollection<string>? roles = null) : ICurrentUser
{
    public string? Id { get; } = id;

    public string? UserName { get; } = userName;

    public bool IsAuthenticated => Id is not null;

    public IEnumerable<Claim> Claims { get; } =
        claims?.Select(pair => new Claim(pair.Key, pair.Value)).ToArray() ?? [];

    public bool IsInRole(string role) => roles?.Contains(role, StringComparer.Ordinal) ?? false;

    public string? FindClaim(string claimType)
    {
        foreach (var claim in Claims)
        {
            if (string.Equals(claim.Type, claimType, StringComparison.Ordinal))
            {
                return claim.Value;
            }
        }

        return null;
    }

    public bool HasClaim(string claimType, string? value = null)
    {
        foreach (var claim in Claims)
        {
            if (string.Equals(claim.Type, claimType, StringComparison.Ordinal)
                && (value is null || string.Equals(claim.Value, value, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }
}
