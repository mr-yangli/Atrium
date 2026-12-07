using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Motte.Modularity;

namespace Motte.Security;

/// <summary>
/// Registers provider-neutral security abstractions. The default identity is anonymous, and a flow
/// becomes a subject only when host code sets an execution principal or an authentication middleware
/// supplies one.
/// </summary>
public sealed class MotteSecurityModule : MotteModule
{
    /// <inheritdoc />
    public override void ConfigureServices(MotteModuleContext context)
    {
        context.Services.TryAddSingleton<IMotteExecutionContext, MotteExecutionContext>();
        context.Services.TryAddSingleton<IMotteCorrelationIdProvider, MotteCorrelationIdProvider>();
        context.Services.TryAddFrameworkDefault(
            ServiceDescriptor.Scoped<ICurrentUser, AmbientCurrentUser>());
    }
}
