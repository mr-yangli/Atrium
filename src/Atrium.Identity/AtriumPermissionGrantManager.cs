using Atrium.Authorization;
using Atrium.Id;
using Atrium.MultiTenancy;
using Atrium.Results;

namespace Atrium.Identity;

/// <inheritdoc />
public sealed class AtriumPermissionGrantManager(
    AtriumIdentityDbContext db,
    IAtriumIdGenerator ids,
    IAtriumPermissionCacheInvalidator cache,
    ICurrentTenant currentTenant) : IAtriumPermissionGrantManager
{
    /// <inheritdoc />
    public async ValueTask<AtriumResult> SetAsync(
        string providerName,
        string resourceId,
        IReadOnlyCollection<string> permissionNames,
        bool isGranted,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);
        ArgumentNullException.ThrowIfNull(permissionNames);
        if (permissionNames.Any(static name => string.IsNullOrWhiteSpace(name)))
        {
            return AtriumResult.Failure(new AtriumError("Identity.PermissionNameInvalid", "Permission names cannot be blank."));
        }

        var names = permissionNames.Distinct(StringComparer.Ordinal).ToArray();
        var existing = await db.PermissionGrants
            .Where(grant => grant.ProviderName == providerName && grant.ResourceId == resourceId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var byName = new Dictionary<string, AtriumPermissionGrantRow>(StringComparer.Ordinal);
        foreach (var grant in existing)
        {
            byName[grant.PermissionName] = grant;
        }

        foreach (var name in names)
        {
            if (byName.TryGetValue(name, out var current))
            {
                current.IsGranted = isGranted;
                continue;
            }

            db.PermissionGrants.Add(new AtriumPermissionGrantRow
            {
                Id = ids.NextId(),
                OwnerKey = AtriumUser.BuildOwnerKey(currentTenant.Id),
                ProviderName = providerName,
                ResourceId = resourceId,
                PermissionName = name,
                IsGranted = isGranted,
            });
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await InvalidateAsync(providerName, resourceId, cancellationToken).ConfigureAwait(false);
        return AtriumResult.Success();
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<string>> GetGrantedAsync(
        string providerName,
        string resourceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);
        return await db.PermissionGrants
            .Where(grant => grant.ProviderName == providerName && grant.ResourceId == resourceId && grant.IsGranted)
            .OrderBy(static grant => grant.PermissionName)
            .Select(static grant => grant.PermissionName)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<AtriumResult> ClearAsync(
        string providerName,
        string resourceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);
        var rows = await db.PermissionGrants
            .Where(grant => grant.ProviderName == providerName && grant.ResourceId == resourceId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var row in rows)
        {
            db.PermissionGrants.Remove(row);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await InvalidateAsync(providerName, resourceId, cancellationToken).ConfigureAwait(false);
        return AtriumResult.Success();
    }

    async ValueTask InvalidateAsync(string providerName, string resourceId, CancellationToken cancellationToken)
    {
        // The tenant sweep covers both user and role grants. A preceding per-user invalidation would only
        // repeat the same epoch bump and pattern scan for entries this sweep already removes.
        await cache.InvalidateTenantAsync(currentTenant.Id, cancellationToken).ConfigureAwait(false);
    }
}
