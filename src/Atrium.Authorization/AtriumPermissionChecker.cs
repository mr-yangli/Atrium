using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>
/// Resolves what the ambient subject may do, combining the defined catalog with the registered providers.
/// </summary>
/// <remarks>
/// <para>
/// An unknown permission name is not granted. Failing closed keeps a typo in a policy from turning into
/// access, and <see cref="IPermissionDefinitionManager.Require"/> is available when a host wants the
/// mistake to be loud instead.
/// </para>
/// <para>
/// The checker is scoped and remembers the resolved set for its scope, so repeated questions in one request
/// cost one cache lookup instead of two per question. The memory is keyed on
/// <see cref="AtriumPermissionInvalidation"/>, which every invalidator counts, so a grant change anywhere
/// makes the next question resolve again.
/// </para>
/// </remarks>
public sealed class AtriumPermissionChecker(
    IPermissionDefinitionManager definitions,
    IEnumerable<IPermissionValueProvider> providers,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IAtriumPermissionCache cache) : IAtriumPermissionChecker
{
    readonly IPermissionValueProvider[] _providers = [.. providers];

    /// <inheritdoc />
    public ValueTask<bool> IsGrantedAsync(string name, CancellationToken cancellationToken = default)
        => EvaluateAsync([name], requireAll: false, cancellationToken);

    /// <inheritdoc />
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

    /// <inheritdoc />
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

        // One request asks several questions (the endpoint policy, then a check inside the service), and
        // each one used to cost two cache round trips. The answer is therefore kept for the scope, keyed on
        // the invalidation count: a grant written during the request, by this scope or any other, makes the
        // very next question resolve again instead of repeating the old answer. The count is read before
        // the answer exists, so a change that lands while it is being computed is caught by the next one.
        var mark = AtriumPermissionInvalidation.Current;
        if (_remembered is not null
            && _rememberedMark == mark
            && _rememberedTenantId == tenantId
            && string.Equals(_rememberedUserId, userId, StringComparison.Ordinal))
        {
            return _remembered;
        }

        // The epoch is read once and reused for the write below, so a revocation that lands while this
        // evaluation is running cannot be undone by the answer that was computed against the old state.
        var epoch = await cache.GetEpochAsync(tenantId, cancellationToken).ConfigureAwait(false);
        var cached = await cache.GetAsync(tenantId, userId, epoch, cancellationToken).ConfigureAwait(false);
        if (cached is not null)
        {
            return Remember(cached, tenantId, userId, mark);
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

            // Two passes, then subtract. Applying the states in provider order made a denial only absolute
            // when the denying provider happened to run last, which is registration order — and with the
            // convention scan ordering by type name, a host-added provider can now easily land after the
            // user provider and silently re-grant what a per-user denial removed.
            var denied = new HashSet<string>(StringComparer.Ordinal);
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
                            denied.Add(state.Key);
                            break;
                    }
                }
            }

            granted.ExceptWith(denied);
        }

        await cache.SetAsync(tenantId, userId, epoch, granted, cancellationToken).ConfigureAwait(false);
        return Remember(granted, tenantId, userId, mark);
    }

    HashSet<string> Remember(HashSet<string> granted, long? tenantId, string? userId, long mark)
    {
        _remembered = granted;
        _rememberedTenantId = tenantId;
        _rememberedUserId = userId;
        _rememberedMark = mark;
        return granted;
    }

    // The set is shared with the cache and must stay read-only, which is the contract of IAtriumPermissionCache.
    HashSet<string>? _remembered;
    long? _rememberedTenantId;
    string? _rememberedUserId;
    long _rememberedMark = -1;
}
