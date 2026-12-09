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

        // Of every pipeline switch this one fails open. With the middleware absent, endpoint authorization
        // metadata stays exactly where it is and nothing reads it, so an [Authorize] route answers every
        // caller — invisible from the outside, because the endpoints themselves still work. The host's reason
        // for placing authorization elsewhere is legitimate; not saying so is not.
        if (context.Options.UseAuthorization == false)
        {
            context.NoteUnavailable(
                "authorization",
                "Motte:AspNetCore:UseAuthorization is false, so [Authorize] and permission policies on "
                + "endpoints are not enforced. Set it back, or place UseAuthorization yourself.");
            return;
        }

        if (context.IsEnabled(context.Options.UseAuthorization, typeof(IAuthorizationPolicyProvider)))
        {
            context.Application.UseAuthorization();
        }
    }
}
