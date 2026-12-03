using Microsoft.Extensions.DependencyInjection;
using Atrium.Authorization;
using Atrium.Id;
using Atrium.MultiTenancy;
using Atrium.Results;

namespace Atrium.Identity;

/// <summary>Reads stored permission grants for the authorization providers.</summary>
/// <remarks>
/// The ambient tenant filter already restricts rows to the current tenant, so the query carries the
/// resources and permission names only.
/// </remarks>
public sealed class AtriumPermissionGrantStore(AtriumIdentityDbContext db) : IPermissionGrantStore
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<PermissionGrantRecord>> FindAsync(
        PermissionGrantQuery query,
        CancellationToken cancellationToken)
    {
        if (query.ResourceIds.Count == 0 || query.PermissionNames.Count == 0)
        {
            return [];
        }

        string[] resources = [.. query.ResourceIds];
        string[] names = [.. query.PermissionNames];
        var providerName = query.ProviderName;
        var rows = await db.PermissionGrants
            .Where(grant => grant.ProviderName == providerName
                && resources.Contains(grant.ResourceId)
                && names.Contains(grant.PermissionName))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return [.. rows.Select(static row => new PermissionGrantRecord(row.PermissionName, row.IsGranted))];
    }
}
