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
        var rows = await db.PermissionGrants
            .Where(grant => grant.ProviderName == providerName && grant.ResourceId == resourceId && grant.IsGranted)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. rows.Select(static row => row.PermissionName).Order(StringComparer.Ordinal)];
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
        // A user's own grants affect only that subject; a role's grants affect an unknown set of members,
        // so the whole tenant scope is dropped instead of waiting out the cache lifetime.
        if (providerName == "U")
        {
            await cache.InvalidateUserAsync(resourceId, cancellationToken).ConfigureAwait(false);
        }

        await cache.InvalidateTenantAsync(currentTenant.Id, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Confirms that a subject belongs to a tenant selected from untrusted request input.
/// </summary>
/// <remarks>
/// The check opens a short-lived scope with the candidate tenant applied, because a
/// <see cref="TenantStorageMode.DatabasePerTenant"/> tenant lives in another database: reading it through
/// the already-resolved session would query the wrong server. The scope ends before this method returns,
/// so a rejection leaves no tenant applied to the request.
/// </remarks>
public sealed class AtriumTenantMemberValidator(
    IServiceProvider services,
    ITenantStore tenantStore) : ITenantMemberValidator
{
    /// <inheritdoc />
    public async ValueTask<bool> IsMemberAsync(
        string? userId,
        long tenantId,
        CancellationToken cancellationToken)
    {
        if (userId is not { Length: > 0 }
            || !long.TryParse(userId, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var subjectId))
        {
            return false;
        }

        var tenant = await tenantStore.FindByIdAsync(tenantId, cancellationToken).ConfigureAwait(false);
        if (tenant is null)
        {
            return false;
        }

        using var scope = services.CreateScope();
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant))
        {
            var db = scope.ServiceProvider.GetRequiredService<AtriumIdentityDbContext>();
            var user = await db.Users
                .Where(candidate => candidate.Id == subjectId)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            return user is { IsEnabled: true };
        }
    }
}
