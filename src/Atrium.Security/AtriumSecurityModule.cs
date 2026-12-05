using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Atrium.Modularity;

namespace Atrium.Security;

/// <summary>
/// Registers provider-neutral security abstractions. The default identity is anonymous, and a flow
/// becomes a subject only when host code sets an execution principal or an authentication middleware
/// supplies one.
/// </summary>
public sealed class AtriumSecurityModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        context.Services.TryAddSingleton<IAtriumExecutionContext, AtriumExecutionContext>();
        context.Services.TryAddSingleton<IAtriumCorrelationIdProvider, AtriumCorrelationIdProvider>();
        context.Services.TryAddFrameworkDefault(
            ServiceDescriptor.Scoped<ICurrentUser, AmbientCurrentUser>());
    }
}
