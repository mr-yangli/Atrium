using Motte.Results;

namespace Motte.Identity;

/// <summary>Writes permission grants and invalidates the cached decisions they affect.</summary>
public interface IMottePermissionGrantManager
{
    /// <summary>Replaces the stored decision for each named permission.</summary>
    ValueTask<MotteResult> SetAsync(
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
    ValueTask<MotteResult> ClearAsync(
        string providerName,
        string resourceId,
        CancellationToken cancellationToken = default);
}
