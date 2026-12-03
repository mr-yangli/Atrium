using Microsoft.AspNetCore.Authorization;

using Atrium.Conventions;
using Microsoft.Extensions.DependencyInjection;

namespace Atrium.Authorization;

/// <summary>
/// Default grant policy: a defined permission becomes a requirement, and an undefined name denies.
/// </summary>
[AtriumRegisterServices(ServiceLifetime.Singleton)]
public sealed class AtriumPermissionGrantPolicy(IPermissionDefinitionManager definitions) : IAtriumPermissionGrantPolicy
{
    /// <inheritdoc />
    public AuthorizationPolicy Build(string permissionName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permissionName);
        var builder = new AuthorizationPolicyBuilder();
        return definitions.Find(permissionName) is null
            // A typo in a policy name must not become access, and must not become an open policy either.
            ? builder.RequireAssertion(static _ => false).Build()
            : builder.AddRequirements(new AtriumPermissionRequirement([permissionName])).Build();
    }
}
