using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;

namespace Atrium.AspNetCore;

/// <summary>
/// Adds the authorization middleware once the principal and the tenant are known.
/// </summary>
/// <remarks>
/// Ahead of rate limiting, payload decryption, and auditing on purpose: a refused request should not
/// spend a rate-limit slot, decrypt a body, or leave an audit row that looks like a real operation.
/// </remarks>
public sealed class AuthorizationPipelineContributor : IAtriumPipelineContributor
{
    /// <inheritdoc />
    public int Order => AtriumPipelineOrder.Authorization;

    /// <inheritdoc />
    public void Configure(AtriumPipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsEnabled(context.Options.UseAuthorization, typeof(IAuthorizationPolicyProvider)))
        {
            context.Application.UseAuthorization();
        }
    }
}
