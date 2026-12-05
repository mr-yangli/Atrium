using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Atrium.AspNetCore;

/// <summary>
/// Adds the authentication middleware whenever a scheme is registered.
/// </summary>
/// <remarks>
/// Everything downstream that reads the principal depends on this step: tenant resolution trusts the tenant
/// claim, authorization trusts the subject, and audit rows name an actor. It is skipped only when the host
/// registered no scheme at all, because the middleware would then have nothing to run.
/// </remarks>
public sealed class AuthenticationPipelineContributor : IAtriumPipelineContributor
{
    /// <inheritdoc />
    public int Order => AtriumPipelineOrder.Authentication;

    /// <inheritdoc />
    public void Configure(AtriumPipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsEnabled(context.Options.UseAuthentication, typeof(IAuthenticationSchemeProvider))
            && context.Services.GetRequiredService<IOptions<AuthenticationOptions>>().Value.Schemes.Any())
        {
            context.Application.UseAuthentication();
        }
    }
}
