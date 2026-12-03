using Spark.Modularity;
using Spark.Security;

namespace Spark.Authorization;

/// <summary>
/// Composition marker for the authorization contracts.
/// </summary>
/// <remarks>
/// Definitions, checkers, and resource evaluators are contracts only. Policy provider and handler
/// registration lives in <c>Spark.Authorization</c>, which is the module that also depends on identity
/// data and caching.
/// </remarks>
[DependsOn(typeof(SparkSecurityModule))]
public sealed class SparkAuthorizationAbstractionsModule : SparkModule;
