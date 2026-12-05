namespace Atrium.Modularity;

/// <summary>
/// Records that Atrium itself registered an implementation, so a later module may improve on it and a host
/// registration never gets discarded.
/// </summary>
/// <remarks>
/// A service collection cannot carry annotation, and deciding "is this ours?" from the implementation's
/// assembly name is a guess that fails the moment a deployment's own assemblies share the prefix — which is
/// exactly what the test book does. The framework therefore says so out loud at registration time, in the
/// same collection, and precedence is read back from that record instead of inferred.
///</remarks>
/// <param name="ServiceType">The contract the placeholder serves.</param>
/// <param name="ImplementationType">The type Atrium registered for it.</param>
public sealed record AtriumFrameworkDefault(Type ServiceType, Type ImplementationType);
