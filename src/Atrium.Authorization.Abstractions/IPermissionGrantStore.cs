using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>Reads stored permission grants, implemented by the identity persistence layer.</summary>
/// <remarks>
/// The query is batched deliberately: a permission check runs on many endpoints, and a store that ignored
/// <see cref="PermissionGrantQuery.PermissionNames"/> would load every grant row on each request. Keeping
/// the contract here lets identity supply the data without referencing the policy engine.
/// </remarks>
public interface IPermissionGrantStore
{
    /// <summary>Finds the grants that apply to the queried resources.</summary>
    ValueTask<IReadOnlyList<PermissionGrantRecord>> FindAsync(
        PermissionGrantQuery query,
        CancellationToken cancellationToken);
}
