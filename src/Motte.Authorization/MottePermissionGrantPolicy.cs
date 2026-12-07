using Microsoft.AspNetCore.Authorization;

using Motte.Conventions;
using Microsoft.Extensions.DependencyInjection;

namespace Motte.Authorization;

/// <summary>
/// Default grant policy: a defined permission becomes a requirement, and an undefined name denies.
/// </summary>
[MotteRegisterServices(ServiceLifetime.Singleton)]
public sealed class MottePermissionGrantPolicy(IPermissionDefinitionManager definitions) : IMottePermissionGrantPolicy
{
    /// <inheritdoc />
    public AuthorizationPolicy Build(string permissionName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permissionName);
        var builder = new AuthorizationPolicyBuilder();
        return definitions.Find(permissionName) is null
            // A typo in a policy name must not become access, and must not become an open policy either.
            ? builder.RequireAssertion(static _ => false).Build()
            : builder.AddRequirements(new MottePermissionRequirement([permissionName])).Build();
    }
}
