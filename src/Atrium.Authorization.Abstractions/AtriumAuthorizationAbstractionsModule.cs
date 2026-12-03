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
public sealed class AtriumAuthorizationAbstractionsModule : AtriumModule;
