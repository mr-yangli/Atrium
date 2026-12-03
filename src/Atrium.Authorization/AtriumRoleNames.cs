using Microsoft.Extensions.DependencyInjection;
using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>Reads the role names of the ambient subject.</summary>
public static class AtriumRoleNames
{
    static readonly string[] ClaimTypes =
    [
        System.Security.Claims.ClaimTypes.Role,
        "role",
        "roles",
        "groups",
    ];

    /// <summary>Extracts distinct role names from authenticated claims only.</summary>
    public static IReadOnlyList<string> Read(ICurrentUser? user)
    {
        if (user is null || !user.IsAuthenticated)
        {
            return [];
        }

        List<string>? names = null;
        foreach (var claim in user.Claims)
        {
            foreach (var claimType in ClaimTypes)
            {
                if (string.Equals(claim.Type, claimType, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(claim.Value))
                {
                    (names ??= []).Add(claim.Value);
                    break;
                }
            }
        }

        return names is null ? [] : [.. names.Distinct(StringComparer.Ordinal)];
    }
}
