using System.Globalization;
using Microsoft.Extensions.Options;
using Atrium.Caching;
using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>Permission checking behavior.</summary>
public sealed class AtriumAuthorizationOptions
{
    /// <summary>
    /// Gets or sets how long a subject's effective grant set is cached. Grant changes invalidate the
    /// cache explicitly, so this bound only limits how long a stale entry survives in another process.
    /// </summary>
    public TimeSpan CacheDuration { get; set; } = TimeSpan.FromMinutes(1);

    internal void Validate()
    {
        if (CacheDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(CacheDuration), null, "The permission cache duration must be positive.");
        }
    }
}

/// <summary>
/// Cache of effective permission sets, with pattern-based invalidation.
/// </summary>
/// <remarks>
/// Values are stored by reference; callers must treat a set returned by <see cref="GetAsync"/> as
/// read-only. Keys carry the tenant and the subject, so a decision computed in the host scope can never be
/// reused inside a tenant, and either dimension can be dropped alone by pattern. Because invalidation is a
/// removal rather than a process-local counter, a shared cache provider propagates it to every instance;
/// with the in-process provider it stays local, which is why the configured lifetime also stays short.
/// Tenant segment <c>t0</c> stands for the host scope, and QuickId never issues identifier 0.
/// </remarks>
public interface IAtriumPermissionCache
{
    /// <summary>Reads a subject's granted permission names, or <see langword="null"/> on a miss.</summary>
    ValueTask<HashSet<string>?> GetAsync(long? tenantId, string? userId, CancellationToken cancellationToken);

    /// <summary>Stores a subject's granted permission names.</summary>
    ValueTask SetAsync(
        long? tenantId,
        string? userId,
        HashSet<string> permissionNames,
        CancellationToken cancellationToken);

    /// <summary>Drops every cached entry for one subject, across tenants.</summary>
    ValueTask InvalidateUserAsync(string userId, CancellationToken cancellationToken);

    /// <summary>Drops every cached entry inside one tenant; pass <see langword="null"/> for the host scope.</summary>
    ValueTask InvalidateTenantAsync(long? tenantId, CancellationToken cancellationToken);

    /// <summary>Drops everything, for changes whose tenant scope is unknown, such as a renamed role.</summary>
    ValueTask InvalidateAllAsync(CancellationToken cancellationToken);
}

/// <inheritdoc />
public sealed class AtriumPermissionCache(
    IAtriumCache cache,
    IOptions<AtriumAuthorizationOptions> options) : IAtriumPermissionCache, IAtriumPermissionCacheInvalidator
{
    const string Area = "authz";
    const string Name = "grants";

    public async ValueTask<HashSet<string>?> GetAsync(
        long? tenantId,
        string? userId,
        CancellationToken cancellationToken)
    {
        var entry = await cache.GetAsync<HashSet<string>>(BuildKey(tenantId, userId), cancellationToken)
            .ConfigureAwait(false);
        return entry?.Value;
    }

    public async ValueTask SetAsync(
        long? tenantId,
        string? userId,
        HashSet<string> permissionNames,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(permissionNames);
        await cache.SetAsync(
            BuildKey(tenantId, userId),
            permissionNames,
            options.Value.CacheDuration,
            cancellationToken).ConfigureAwait(false);
    }

    public ValueTask InvalidateUserAsync(string userId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        // One pattern drops the subject across every tenant, and a shared provider propagates the drop
        // to the other instances instead of waiting out the cache lifetime.
        return cache.RemoveByPatternAsync(
            AtriumCacheKey.Build(Area, Name, "*", UserSegment(userId)),
            cancellationToken);
    }

    public ValueTask InvalidateTenantAsync(long? tenantId, CancellationToken cancellationToken)
        => cache.RemoveByPatternAsync(
            AtriumCacheKey.Build(Area, Name, TenantSegment(tenantId), "*"),
            cancellationToken);

    public ValueTask InvalidateAllAsync(CancellationToken cancellationToken) => cache.ClearAsync(cancellationToken);

    static string TenantSegment(long? tenantId)
        => "t" + (tenantId ?? 0).ToString(CultureInfo.InvariantCulture);

    static string UserSegment(string userId) => "u" + userId;

    string BuildKey(long? tenantId, string? userId)
        => AtriumCacheKey.Build(
            Area,
            Name,
            // Both dimensions are in the key so either one can be invalidated by pattern alone.
            TenantSegment(tenantId),
            UserSegment(userId ?? "anonymous"));
}

/// <summary>
/// Resolves what the ambient subject may do, combining the defined catalog with the registered providers.
/// </summary>
/// <remarks>
/// An unknown permission name is not granted. Failing closed keeps a typo in a policy from turning into
/// access, and <see cref="IPermissionDefinitionManager.Require"/> is available when a host wants the
/// mistake to be loud instead.
/// </remarks>
public sealed class AtriumPermissionChecker(
    IPermissionDefinitionManager definitions,
    IEnumerable<IPermissionValueProvider> providers,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IAtriumPermissionCache cache) : IAtriumPermissionChecker
{
    readonly IPermissionValueProvider[] _providers = [.. providers];

    public ValueTask<bool> IsGrantedAsync(string name, CancellationToken cancellationToken = default)
        => EvaluateAsync([name], requireAll: false, cancellationToken);

    public async ValueTask<IReadOnlyDictionary<string, bool>> IsGrantedAsync(
        IReadOnlyCollection<string> names,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        var granted = await GetGrantedSetAsync(cancellationToken).ConfigureAwait(false);
        var results = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            results[name] = granted.Contains(name);
        }

        return results;
    }

    public ValueTask<bool> IsGrantedAnyAsync(
        IReadOnlyCollection<string> names,
        CancellationToken cancellationToken = default)
        => EvaluateAsync(names, requireAll: false, cancellationToken);

    async ValueTask<bool> EvaluateAsync(
        IReadOnlyCollection<string> names,
        bool requireAll,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (names.Count == 0)
        {
            return requireAll;
        }

        var granted = await GetGrantedSetAsync(cancellationToken).ConfigureAwait(false);
        foreach (var name in names)
        {
            if (granted.Contains(name) != requireAll)
            {
                return !requireAll;
            }
        }

        return requireAll;
    }

    async ValueTask<HashSet<string>> GetGrantedSetAsync(CancellationToken cancellationToken)
    {
        var userId = currentUser.IsAuthenticated ? currentUser.Id : null;
        var tenantId = currentTenant.Id;
        var cached = await cache.GetAsync(tenantId, userId, cancellationToken).ConfigureAwait(false);
        if (cached is not null)
        {
            return cached;
        }

        // The whole defined catalog is evaluated once per subject so the cached answer does not depend
        // on which names an individual request happened to ask about.
        var defined = definitions.GetPermissions();
        var names = new string[defined.Count];
        for (var index = 0; index < defined.Count; index++)
        {
            names[index] = defined[index].Name;
        }

        var granted = new HashSet<string>(StringComparer.Ordinal);
        if (_providers.Length > 0 && names.Length > 0)
        {
            var context = new PermissionCheckContext(
                currentUser,
                currentTenant,
                AtriumRoleNames.Read(currentUser),
                names);

            foreach (var provider in _providers)
            {
                var states = await provider.CheckAsync(context, cancellationToken).ConfigureAwait(false);
                foreach (var state in states)
                {
                    switch (state.Value)
                    {
                        case PermissionGrantState.Granted:
                            granted.Add(state.Key);
                            break;
                        case PermissionGrantState.Denied:
                            // A denial is absolute, so a restrictive record can override a broader grant.
                            granted.Remove(state.Key);
                            break;
                    }
                }
            }
        }

        await cache.SetAsync(tenantId, userId, granted, cancellationToken).ConfigureAwait(false);
        return granted;
    }
}
