namespace Atrium.Authorization;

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
