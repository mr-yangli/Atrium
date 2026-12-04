using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Atrium.Caching;
using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Settings;

/// <summary>
/// Resolves settings through the documented chain: subject row, tenant row, host row, deployment
/// configuration, declared default.
/// </summary>
/// <remarks>
/// <para>
/// Only overrides are stored, so a new tenant inherits every declared default without a backfill, and
/// deleting a row genuinely restores the level above rather than restoring a copy of the default.
/// </para>
/// <para>
/// <see cref="IAtriumCache"/> is optional here, unlike the permission cache: without a provider every read
/// hits the store, which costs a query and cannot be wrong. A deployment that wants the cached path wires a
/// provider and gets invalidation on write.
/// </para>
/// </remarks>
public sealed class AtriumSettingManager(
    IAtriumSettingDefinitionManager definitions,
    IAtriumSettingStore store,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IConfiguration configuration,
    IOptions<AtriumSettingsOptions> options,
    IAtriumCache? cache) : IAtriumSettingManager
{
    const string CacheNamespace = "setting";

    /// <inheritdoc />
    public bool IsDeclared(string name) => definitions.GetOrNull(name) is not null;

    /// <inheritdoc />
    public async ValueTask<string?> GetAsync(string name, CancellationToken cancellationToken = default)
    {
        var definition = definitions.Get(name);
        var key = CacheKey(definition);
        if (cache is not null && CacheDuration > TimeSpan.Zero)
        {
            var cached = await cache.GetAsync<string>(key, cancellationToken).ConfigureAwait(false);
            if (cached is not null)
            {
                return cached.Value;
            }
        }

        var value = await ResolveAsync(definition, cancellationToken).ConfigureAwait(false);
        if (cache is not null && CacheDuration > TimeSpan.Zero)
        {
            await cache.SetAsync(key, value, CacheDuration, cancellationToken).ConfigureAwait(false);
        }

        return value;
    }

    /// <inheritdoc />
    public async ValueTask<T?> GetAsync<T>(
        string name,
        T? fallback = default,
        CancellationToken cancellationToken = default)
    {
        var definition = definitions.Get(name);
        var text = await GetAsync(name, cancellationToken).ConfigureAwait(false);
        if (text is null)
        {
            return fallback;
        }

        try
        {
            return definition.ParseAs(text, typeof(T)) is T typed ? typed : fallback;
        }
        catch (Exception exception) when (exception is FormatException or InvalidCastException or OverflowException
                                          or ArgumentException)
        {
            // A stored value that no longer fits the declaration is a deployment fault, not a silent default.
            throw new AtriumSettingValidationException(name, $"The stored value cannot be read as {typeof(T).Name}.", exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<AtriumSettingValue>> GetAllAsync(
        bool includeSensitive = false,
        CancellationToken cancellationToken = default)
    {
        var declarations = definitions.GetAll();
        if (declarations.Count == 0)
        {
            return [];
        }

        // One read for every override that can apply to this scope pair, then resolve in memory. The
        // per-name cache is deliberately bypassed: this is a management read, and asking the cache 100
        // questions to answer one screen would cost more than the single query it avoids.
        var subject = currentUser.IsAuthenticated ? currentUser.Id : null;
        var rows = await store.GetAllAsync(currentTenant.Id, subject, cancellationToken).ConfigureAwait(false);

        var host = new Dictionary<string, string>(StringComparer.Ordinal);
        var tenant = new Dictionary<string, string>(StringComparer.Ordinal);
        var user = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.UserId is not null)
            {
                user[row.Name] = row.Value;
            }
            else if (row.TenantId is not null)
            {
                tenant[row.Name] = row.Value;
            }
            else
            {
                host[row.Name] = row.Value;
            }
        }

        var prefix = options.Value.ConfigurationPrefix;
        var result = new List<AtriumSettingValue>(declarations.Count);
        foreach (var definition in declarations)
        {
            if (definition.IsSensitive && !includeSensitive)
            {
                continue;
            }

            var value = (definition.Scope == AtriumSettingScope.User && subject is not null
                    ? user.GetValueOrDefault(definition.Name)
                    : null)
                ?? (currentTenant.IsAvailable ? tenant.GetValueOrDefault(definition.Name) : null)
                ?? host.GetValueOrDefault(definition.Name)
                ?? configuration[$"{prefix}:{definition.Name}"]
                ?? definition.DefaultValue;

            if (value is not null)
            {
                result.Add(new AtriumSettingValue(definition.Name, value, currentTenant.Id, subject));
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async ValueTask SetAsync(string name, string value, CancellationToken cancellationToken = default)
    {
        var definition = definitions.Get(name);
        definition.Validate(value);
        var (tenantId, userId) = WriteTarget(definition, currentUser.Id);
        await store.SetAsync(name, value, tenantId, userId, cancellationToken).ConfigureAwait(false);
        await InvalidateAsync(definition, tenantId, userId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask SetForUserAsync(
        string userId,
        string name,
        string value,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var definition = definitions.Get(name);
        definition.Validate(value);
        if (definition.Scope != AtriumSettingScope.User)
        {
            throw new AtriumSettingScopeException(name, definition.Scope);
        }

        await store.SetAsync(name, value, currentTenant.Id, userId, cancellationToken).ConfigureAwait(false);
        await InvalidateAsync(definition, currentTenant.Id, userId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        var definition = definitions.Get(name);
        var (tenantId, userId) = WriteTarget(definition, currentUser.Id);
        await store.DeleteAsync(name, tenantId, userId, cancellationToken).ConfigureAwait(false);
        await InvalidateAsync(definition, tenantId, userId, cancellationToken).ConfigureAwait(false);
    }

    async ValueTask<string?> ResolveAsync(AtriumSettingDefinition definition, CancellationToken cancellationToken)
    {
        var userId = SubjectId(definition);
        if (userId is not null)
        {
            var own = await store.GetAsync(definition.Name, currentTenant.Id, userId, cancellationToken).ConfigureAwait(false);
            if (own is not null)
            {
                return own;
            }
        }

        if (currentTenant.IsAvailable)
        {
            var tenant = await store.GetAsync(definition.Name, currentTenant.Id, null, cancellationToken).ConfigureAwait(false);
            if (tenant is not null)
            {
                return tenant;
            }
        }

        var host = await store.GetAsync(definition.Name, null, null, cancellationToken).ConfigureAwait(false);
        if (host is not null)
        {
            return host;
        }

        var configured = configuration[$"{options.Value.ConfigurationPrefix}:{definition.Name}"];
        return configured ?? definition.DefaultValue;
    }

    (long? TenantId, string? UserId) WriteTarget(AtriumSettingDefinition definition, string? subjectId)
    {
        // The scope is a ceiling, not a target: the row lands at the level the caller is acting from, and a
        // caller deeper than the declaration is refused. A host may still write the app-wide default of a
        // user preference, which is the only way a fresh install gets a sensible starting value.
        if (definition.Scope == AtriumSettingScope.Host && currentTenant.IsAvailable)
        {
            throw new AtriumSettingScopeException(definition.Name, definition.Scope);
        }

        return definition.Scope == AtriumSettingScope.User && subjectId is not null
            ? (currentTenant.Id, subjectId)
            : (currentTenant.Id, null);
    }

    string? SubjectId(AtriumSettingDefinition definition)
        => definition.Scope == AtriumSettingScope.User && currentUser.IsAuthenticated ? currentUser.Id : null;

    string CacheKey(AtriumSettingDefinition definition)
        => $"{CacheNamespace}:t{currentTenant.Id?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "host"}:u{SubjectId(definition) ?? "-"}:{definition.Name}";

    TimeSpan CacheDuration => options.Value.CacheDuration;

    async ValueTask InvalidateAsync(
        AtriumSettingDefinition definition,
        long? tenantId,
        string? userId,
        CancellationToken cancellationToken)
    {
        if (cache is null)
        {
            return;
        }

        // Drop every cached value for the affected scope pair. Names are suffixes of one prefix, so an
        // override cannot leave a stale sibling behind.
        await cache.RemoveByPrefixAsync(
            $"{CacheNamespace}:t{tenantId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "host"}:u{userId ?? "-"}:",
            cancellationToken).ConfigureAwait(false);
    }
}
