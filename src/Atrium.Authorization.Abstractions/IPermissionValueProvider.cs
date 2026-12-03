using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>Result of one permission value provider's opinion.</summary>
public enum PermissionGrantState
{
    /// <summary>The provider has no knowledge of this permission; the next provider decides.</summary>
    Undecided = 0,

    /// <summary>The provider grants the permission.</summary>
    Granted = 1,

    /// <summary>
    /// The provider denies the permission. A denial wins over grants from other providers, so a role or
    /// tenant restriction can override a permissive grant without editing every grant record.
    /// </summary>
    Denied = 2,
}

/// <summary>Inputs a permission value provider needs to decide a batch of permissions.</summary>
/// <param name="User">Authenticated subject, or <see langword="null"/> for an anonymous request.</param>
/// <param name="Tenant">Ambient tenant, or <see langword="null"/> for the host.</param>
/// <param name="RoleNames">Role names taken from the authenticated identities only.</param>
/// <param name="PermissionNames">Permissions being evaluated in this pass.</param>
public readonly record struct PermissionCheckContext(
    ICurrentUser? User,
    ICurrentTenant? Tenant,
    IReadOnlyList<string> RoleNames,
    IReadOnlyCollection<string> PermissionNames);

/// <summary>Supplies grant information from one source, such as role grants or user grants.</summary>
/// <remarks>
/// Providers answer for a batch so one request costs one lookup instead of one per permission. Names the
/// provider has no record of must be omitted rather than reported as undecided, and every lookup must be
/// scoped by tenant: a permission granted in one tenant is not a fact in another.
/// </remarks>
public interface IPermissionValueProvider
{
    /// <summary>Gets a stable provider name for diagnostics and grant records.</summary>
    string Name { get; }

    /// <summary>Evaluates the requested permissions for the given context.</summary>
    ValueTask<IReadOnlyDictionary<string, PermissionGrantState>> CheckAsync(
        PermissionCheckContext context,
        CancellationToken cancellationToken);
}

/// <summary>Answers permission questions for the ambient subject and tenant.</summary>
public interface IAtriumPermissionChecker
{
    /// <summary>Checks one permission.</summary>
    ValueTask<bool> IsGrantedAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Checks several permissions in one pass, keyed by name.</summary>
    ValueTask<IReadOnlyDictionary<string, bool>> IsGrantedAsync(
        IReadOnlyCollection<string> names,
        CancellationToken cancellationToken = default);

    /// <summary>Checks whether any of the given permissions is granted.</summary>
    ValueTask<bool> IsGrantedAnyAsync(
        IReadOnlyCollection<string> names,
        CancellationToken cancellationToken = default);
}
