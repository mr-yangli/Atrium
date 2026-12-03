using Microsoft.AspNetCore.Authorization;

namespace Spark.Authorization;

/// <summary>Requires one or more Spark permissions.</summary>
/// <remarks>
/// The requirement carries permission names rather than a resolved grant, so evaluation happens against
/// the ambient subject and tenant at request time instead of being baked into the policy.
/// </remarks>
public sealed class SparkPermissionRequirement : IAuthorizationRequirement
{
    /// <summary>Creates a permission requirement.</summary>
    /// <param name="permissionNames">Permissions to check.</param>
    /// <param name="requireAllPermissions">
    /// When <see langword="true"/> every name is required; when <see langword="false"/> any one is enough.
    /// </param>
    public SparkPermissionRequirement(IReadOnlyList<string> permissionNames, bool requireAllPermissions = false)
    {
        ArgumentNullException.ThrowIfNull(permissionNames);
        if (permissionNames.Count == 0)
        {
            throw new ArgumentException("A permission requirement needs at least one permission.", nameof(permissionNames));
        }

        foreach (var name in permissionNames)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
        }

        PermissionNames = permissionNames;
        RequireAllPermissions = requireAllPermissions;
    }

    /// <summary>Gets the permissions this requirement checks.</summary>
    public IReadOnlyList<string> PermissionNames { get; }

    /// <summary>Gets whether every permission is required.</summary>
    public bool RequireAllPermissions { get; }
}

/// <summary>Builds the policy that a bare permission name stands for.</summary>
public interface ISparkPermissionGrantPolicy
{
    /// <summary>Creates a policy for the given permission name.</summary>
    AuthorizationPolicy Build(string permissionName);
}

/// <summary>
/// Default grant policy: a defined permission becomes a requirement, and an undefined name denies.
/// </summary>
public sealed class SparkPermissionGrantPolicy(IPermissionDefinitionManager definitions) : ISparkPermissionGrantPolicy
{
    /// <inheritdoc />
    public AuthorizationPolicy Build(string permissionName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permissionName);
        var builder = new AuthorizationPolicyBuilder();
        return definitions.Find(permissionName) is null
            // A typo in a policy name must not become access, and must not become an open policy either.
            ? builder.RequireAssertion(static _ => false).Build()
            : builder.AddRequirements(new SparkPermissionRequirement([permissionName])).Build();
    }
}

/// <summary>
/// Turns an unknown policy name into a permission policy, so an endpoint can authorize by permission name.
/// </summary>
/// <remarks>
/// Explicitly registered policies always win, which keeps host built-ins such as <c>Authenticated</c>
/// working.
/// </remarks>
public sealed class SparkPermissionPolicyProvider(
    IAuthorizationPolicyProvider fallback,
    ISparkPermissionGrantPolicy grantPolicy) : IAuthorizationPolicyProvider
{
    /// <inheritdoc />
    public async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policyName);
        return await fallback.GetPolicyAsync(policyName).ConfigureAwait(false) ?? grantPolicy.Build(policyName);
    }

    /// <inheritdoc />
    public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => fallback.GetDefaultPolicyAsync();

    /// <inheritdoc />
    public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => fallback.GetFallbackPolicyAsync();
}

/// <summary>Evaluates <see cref="SparkPermissionRequirement"/> against the ambient subject.</summary>
public sealed class SparkPermissionHandler(ISparkPermissionChecker checker) : AuthorizationHandler<SparkPermissionRequirement>
{
    /// <inheritdoc />
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        SparkPermissionRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(requirement);
        var states = await checker.IsGrantedAsync([.. requirement.PermissionNames], CancellationToken.None)
            .ConfigureAwait(false);

        var satisfied = requirement.RequireAllPermissions;
        foreach (var name in requirement.PermissionNames)
        {
            var granted = states.TryGetValue(name, out var value) && value;
            if (requirement.RequireAllPermissions)
            {
                satisfied &= granted;
            }
            else if (granted)
            {
                satisfied = true;
                break;
            }
        }

        if (satisfied)
        {
            context.Succeed(requirement);
        }
    }
}
