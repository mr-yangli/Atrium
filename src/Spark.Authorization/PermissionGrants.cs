using Spark.MultiTenancy;
using Spark.Security;

namespace Spark.Authorization;

/// <summary>A stored permission decision for one resource.</summary>
/// <param name="PermissionName">Permission the record is about.</param>
/// <param name="IsGranted">
/// <see langword="true"/> grants the permission, <see langword="false"/> denies it. A denial outranks a
/// grant from another provider, so a tenant or role restriction does not need every grant edited.
/// </param>
public readonly record struct PermissionGrantRecord(string PermissionName, bool IsGranted);

/// <summary>Lookup for stored grants.</summary>
/// <param name="TenantId">Tenant scope, or <see langword="null"/> for host-wide records.</param>
/// <param name="ProviderName">Provider being consulted, such as <c>R</c> for roles.</param>
/// <param name="ResourceIds">Subjects of the grants, such as role names or user identifiers.</param>
/// <param name="PermissionNames">Permissions the caller needs, so a store can fetch a bounded set.</param>
public readonly record struct PermissionGrantQuery(
    long? TenantId,
    string ProviderName,
    IReadOnlyCollection<string> ResourceIds,
    IReadOnlyCollection<string> PermissionNames);

/// <summary>Reads stored permission grants, implemented by the identity persistence layer.</summary>
/// <remarks>
/// The query is batched deliberately: a permission check runs on many endpoints, and a store that ignored
/// <see cref="PermissionGrantQuery.PermissionNames"/> would load every grant row on each request.
/// </remarks>
public interface IPermissionGrantStore
{
    /// <summary>Finds the grants that apply to the queried resources.</summary>
    ValueTask<IReadOnlyList<PermissionGrantRecord>> FindAsync(
        PermissionGrantQuery query,
        CancellationToken cancellationToken);
}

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
