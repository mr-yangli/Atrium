using Microsoft.Extensions.DependencyInjection.Extensions;
using Motte.Modularity;
using Motte.Security;

namespace Motte.Authorization;

/// <summary>
/// Composition marker for the authorization contracts.
/// </summary>
/// <remarks>
/// Definitions, checkers, and resource evaluators are contracts only. Policy provider and handler
/// registration lives in <c>Motte.Authorization</c>, which is the module that also depends on identity
/// data and caching.
/// </remarks>
[DependsOn(typeof(MotteSecurityModule))]
public sealed class MotteAuthorizationAbstractionsModule : MotteModule
{
    /// <inheritdoc />
    public override void PostConfigureServices(MotteModuleContext context)
    {
        // Post runs after every module's configuration, so a host that wired the real cache keeps it and a
        // host without one still composes: identity writes need an invalidator to exist, not a cache to
        // exist. Doing this in the configuration phase would let the no-op win the TryAdd race.
        context.Services.TryAddSingleton<IMottePermissionCacheInvalidator, NoopPermissionCacheInvalidator>();
    }
}
