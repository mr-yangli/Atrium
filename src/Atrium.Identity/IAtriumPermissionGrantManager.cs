using Microsoft.Extensions.DependencyInjection;
using Atrium.Authorization;
using Atrium.Id;
using Atrium.MultiTenancy;
using Atrium.Results;

namespace Atrium.Identity;

/// <summary>Writes permission grants and invalidates the cached decisions they affect.</summary>
public interface IAtriumPermissionGrantManager
{
    /// <summary>Replaces the stored decision for each named permission.</summary>
    ValueTask<AtriumResult> SetAsync(
        string providerName,
        string resourceId,
        IReadOnlyCollection<string> permissionNames,
        bool isGranted,
        CancellationToken cancellationToken = default);

    /// <summary>Lists the permissions currently granted to one resource.</summary>
    ValueTask<IReadOnlyList<string>> GetGrantedAsync(
        string providerName,
        string resourceId,
        CancellationToken cancellationToken = default);

    /// <summary>Removes every grant recorded for one resource.</summary>
    ValueTask<AtriumResult> ClearAsync(
        string providerName,
        string resourceId,
        CancellationToken cancellationToken = default);
}
