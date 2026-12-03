using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using Spark.Caching;
using Spark.MultiTenancy;
using Spark.Security;

namespace Spark.Authorization;

/// <summary>Permission checking behavior.</summary>
public sealed class SparkAuthorizationOptions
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
/// Cache of effective permission sets, with explicit invalidation.
/// </summary>
/// <remarks>
/// Values are stored by reference; callers must treat a set returned by <see cref="GetAsync"/> as
/// read-only. Cache keys carry the tenant identifier as well as its generation, so a decision computed
/// in the host scope can never be reused inside a tenant.
/// Invalidation works through generations, so a change does not require enumerating every subject: keys
/// carry the generation they were computed under, and bumping a generation makes those entries unreachable
/// while their lifetime reclaims the memory. Generations are process local; a multi-node deployment needs a
/// shared invalidation signal, which is why the duration stays short.
/// </remarks>
public interface ISparkPermissionCache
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
public sealed class SparkPermissionCache(
    ISparkCache cache,
    IOptions<SparkAuthorizationOptions> options) : ISparkPermissionCache, ISparkPermissionCacheInvalidator
{
    const string Area = "authz";
    const string Name = "grants";

    long _globalGeneration;

    // null (host scope) is represented by a sentinel: ConcurrentDictionary rejects nullable keys.
    readonly ConcurrentDictionary<long, long> _tenantGenerations = new();
    const long HostGenerationKey = long.MinValue;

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

        // The subject is the leading segment, so one removal covers every tenant that user appears in.
        var prefix = SparkCacheKey.Build(Area, Name, $"u:{userId}");
        return cache.RemoveByPrefixAsync(prefix, cancellationToken);
    }

    public ValueTask InvalidateTenantAsync(long? tenantId, CancellationToken cancellationToken)
    {
        _tenantGenerations.AddOrUpdate(TenantKey(tenantId), static _ => 1, static (_, current) => current + 1);
        return ValueTask.CompletedTask;
    }

    public ValueTask InvalidateAllAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _globalGeneration);
        _tenantGenerations.Clear();
        return ValueTask.CompletedTask;
    }

    static long TenantKey(long? tenantId) => tenantId ?? HostGenerationKey;

    string BuildKey(long? tenantId, string? userId)
    {
        var key = TenantKey(tenantId);
        return SparkCacheKey.Build(
            Area,
            Name,
            $"u:{userId ?? "-"}",
            // The identifier must be part of the key: a generation alone is shared by every tenant
            // until invalidation, which would reuse a host decision inside that tenant.
            key,
            $"tg:{_tenantGenerations.GetOrAdd(key, static _ => 0L)}",
            $"g:{Volatile.Read(ref _globalGeneration)}");
    }
}

/// <summary>
/// Resolves what the ambient subject may do, combining the defined catalog with the registered providers.
/// </summary>
/// <remarks>
/// An unknown permission name is not granted. Failing closed keeps a typo in a policy from turning into
/// access, and <see cref="IPermissionDefinitionManager.Require"/> is available when a host wants the
/// mistake to be loud instead.
/// </remarks>
public sealed class SparkPermissionChecker(
    IPermissionDefinitionManager definitions,
    IEnumerable<IPermissionValueProvider> providers,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    ISparkPermissionCache cache) : ISparkPermissionChecker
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
                SparkRoleNames.Read(currentUser),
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
