using Atrium.Conventions;
using Microsoft.Extensions.DependencyInjection;

namespace Atrium.Authorization;

/// <summary>Supplies grant information from one source, such as role grants or user grants.</summary>
/// <remarks>
/// Providers answer for a batch so one request costs one lookup instead of one per permission. Names the
/// provider has no record of must be omitted rather than reported as undecided, and every lookup must be
/// scoped by tenant: a permission granted in one tenant is not a fact in another.
/// </remarks>
[AtriumCollectionContract(ServiceLifetime.Scoped)]
public interface IPermissionValueProvider
{
    /// <summary>Gets a stable provider name for diagnostics and grant records.</summary>
    string Name { get; }

    /// <summary>Evaluates the requested permissions for the given context.</summary>
    ValueTask<IReadOnlyDictionary<string, PermissionGrantState>> CheckAsync(
        PermissionCheckContext context,
        CancellationToken cancellationToken);
}
