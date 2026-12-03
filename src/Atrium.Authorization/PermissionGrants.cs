namespace Atrium.Authorization;

/// <summary>Grants permissions that the subject's roles carry.</summary>
public sealed class RolePermissionValueProvider(IPermissionGrantStore store) : IPermissionValueProvider
{
    /// <summary>Provider name stored with role grants.</summary>
    public const string ProviderName = "R";

    /// <inheritdoc />
    public string Name => ProviderName;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<string, PermissionGrantState>> CheckAsync(
        PermissionCheckContext context,
        CancellationToken cancellationToken)
    {
        if (context.RoleNames.Count == 0 || context.PermissionNames.Count == 0)
        {
            return Empty;
        }

        var query = new PermissionGrantQuery(
            context.Tenant?.Id,
            ProviderName,
            context.RoleNames,
            context.PermissionNames);
        var grants = await store.FindAsync(query, cancellationToken).ConfigureAwait(false);
        return ToStates(grants);
    }

    static IReadOnlyDictionary<string, PermissionGrantState> ToStates(
        IReadOnlyList<PermissionGrantRecord> grants)
    {
        if (grants.Count == 0)
        {
            return Empty;
        }

        var states = new Dictionary<string, PermissionGrantState>(StringComparer.Ordinal);
        foreach (var grant in grants)
        {
            // Within one provider, an explicit denial for the same role set wins over a grant.
            if (!grant.IsGranted || !states.ContainsKey(grant.PermissionName))
            {
                states[grant.PermissionName] = grant.IsGranted
                    ? PermissionGrantState.Granted
                    : PermissionGrantState.Denied;
            }
        }

        return states;
    }

    static readonly IReadOnlyDictionary<string, PermissionGrantState> Empty =
        new Dictionary<string, PermissionGrantState>(StringComparer.Ordinal);
}

/// <summary>Grants permissions assigned to the subject directly.</summary>
public sealed class UserPermissionValueProvider(IPermissionGrantStore store) : IPermissionValueProvider
{
    /// <summary>Provider name stored with per-user grants.</summary>
    public const string ProviderName = "U";

    /// <inheritdoc />
    public string Name => ProviderName;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<string, PermissionGrantState>> CheckAsync(
        PermissionCheckContext context,
        CancellationToken cancellationToken)
    {
        if (context.User is not { IsAuthenticated: true } user
            || user.Id is not { } userId
            || context.PermissionNames.Count == 0)
        {
            return Empty;
        }

        var grants = await store.FindAsync(
            new PermissionGrantQuery(context.Tenant?.Id, ProviderName, [userId], context.PermissionNames),
            cancellationToken).ConfigureAwait(false);

        if (grants.Count == 0)
        {
            return Empty;
        }

        var states = new Dictionary<string, PermissionGrantState>(StringComparer.Ordinal);
        foreach (var grant in grants)
        {
            states[grant.PermissionName] = grant.IsGranted
                ? PermissionGrantState.Granted
                : PermissionGrantState.Denied;
        }

        return states;
    }

    static readonly IReadOnlyDictionary<string, PermissionGrantState> Empty =
        new Dictionary<string, PermissionGrantState>(StringComparer.Ordinal);
}
