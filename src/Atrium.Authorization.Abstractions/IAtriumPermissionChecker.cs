using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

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
