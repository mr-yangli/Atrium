using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;

namespace Motte.AspNetCore;

/// <summary>
/// Adds the authorization middleware once the principal and the tenant are known.
/// </summary>
/// <remarks>
/// Ahead of rate limiting, payload decryption, and auditing on purpose: a refused request should not
/// spend a rate-limit slot, decrypt a body, or leave an audit row that looks like a real operation.
/// </remarks>
public sealed class AuthorizationPipelineContributor : IMottePipelineContributor
{
    /// <inheritdoc />
    public int Order => MottePipelineOrder.Authorization;

    /// <inheritdoc />
    public void Configure(MottePipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsEnabled(context.Options.UseAuthorization, typeof(IAuthorizationPolicyProvider)))
        {
            context.Application.UseAuthorization();
        }
    }
}
