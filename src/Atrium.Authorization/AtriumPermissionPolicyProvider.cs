using Microsoft.AspNetCore.Authorization;

namespace Atrium.Authorization;

/// <summary>
/// Turns an unknown policy name into a permission policy, so an endpoint can authorize by permission name.
/// </summary>
/// <remarks>
/// Explicitly registered policies always win, which keeps host built-ins such as <c>Authenticated</c>
/// working.
/// </remarks>
public sealed class AtriumPermissionPolicyProvider(
    IAuthorizationPolicyProvider fallback,
    IAtriumPermissionGrantPolicy grantPolicy) : IAuthorizationPolicyProvider
{
    /// <inheritdoc />
    public async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policyName);
        return await fallback.GetPolicyAsync(policyName).ConfigureAwait(false) ?? grantPolicy.Build(policyName);
    }

    /// <inheritdoc />
    public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => fallback.GetDefaultPolicyAsync();

    /// <inheritdoc />
    public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => fallback.GetFallbackPolicyAsync();
}
