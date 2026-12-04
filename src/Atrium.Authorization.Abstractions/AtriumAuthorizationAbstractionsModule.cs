using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Atrium.Modularity;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>
/// Composition marker for the authorization contracts.
/// </summary>
/// <remarks>
/// Definitions, checkers, and resource evaluators are contracts only. Policy provider and handler
/// registration lives in <c>Atrium.Authorization</c>, which is the module that also depends on identity
/// data and caching.
/// </remarks>
[DependsOn(typeof(AtriumSecurityModule))]
public sealed class AtriumAuthorizationAbstractionsModule : AtriumModule
{
    /// <inheritdoc />
    public override void PostConfigureServices(AtriumModuleContext context)
    {
        // Post runs after every module's configuration, so a host that wired the real cache keeps it and a
        // host without one still composes: identity writes need an invalidator to exist, not a cache to
        // exist. Doing this in the configuration phase would let the no-op win the TryAdd race.
        context.Services.TryAddSingleton<IAtriumPermissionCacheInvalidator, NoopPermissionCacheInvalidator>();
    }
}
