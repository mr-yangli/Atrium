using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Motte.Caching;
using Motte.MultiTenancy;
using Motte.Security;

namespace Motte.Settings;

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
/// <see cref="IMotteCache"/> is optional here, unlike the permission cache: without a provider every read
/// hits the store, which costs a query and cannot be wrong. A deployment that wants the cached path wires a
/// provider and gets invalidation on write.
/// </para>
/// </remarks>
public sealed class MotteSettingManager(
    IMotteSettingDefinitionManager definitions,
    IMotteSettingStore store,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IConfiguration configuration,
    IOptions<MotteSettingsOptions> options,
    IMotteCache? cache = null) : IMotteSettingManager
{
    const string CacheNamespace = "setting";

    /// <inheritdoc />
    public bool IsDeclared(string name) => definitions.GetOrNull(name) is not null;

    /// <inheritdoc />
    public async ValueTask<string?> GetAsync(string name, CancellationToken cancellationToken = default)
    {
        var definition = definitions.Get(name);
        var key = CacheKey(definition);
        if (UseCache(definition))
        {
            var cached = await cache!.GetAsync<string>(key, cancellationToken).ConfigureAwait(false);
            if (cached is not null)
            {
                return cached.Value;
            }
        }

        var value = await ResolveAsync(definition, cancellationToken).ConfigureAwait(false);
        if (UseCache(definition))
        {
            await cache!.SetAsync(key, value, CacheDuration, cancellationToken).ConfigureAwait(false);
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
            throw new MotteSettingValidationException(name, $"The stored value cannot be read as {typeof(T).Name}.", exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<MotteSettingValue>> GetAllAsync(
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
        var result = new List<MotteSettingValue>(declarations.Count);
        foreach (var definition in declarations)
        {
            if (definition.IsSensitive && !includeSensitive)
            {
                continue;
            }

            var value = (definition.Scope == MotteSettingScope.User && subject is not null
                    ? user.GetValueOrDefault(definition.Name)
                    : null)
                ?? (currentTenant.IsAvailable ? tenant.GetValueOrDefault(definition.Name) : null)
                ?? host.GetValueOrDefault(definition.Name)
                ?? configuration[$"{prefix}:{definition.Name}"]
                ?? definition.DefaultValue;

            if (value is not null)
            {
                result.Add(new MotteSettingValue(definition.Name, value, currentTenant.Id, subject));
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async ValueTask SetAsync(string name, string value, CancellationToken cancellationToken = default)
    {
        var definition = definitions.Get(name);
        definition.Validate(value);
        var tenantId = WriteTarget(definition);
        await store.SetAsync(name, value, tenantId, null, cancellationToken).ConfigureAwait(false);
        await InvalidateAsync(definition, tenantId, null, cancellationToken).ConfigureAwait(false);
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
        if (definition.Scope != MotteSettingScope.User)
        {
            throw new MotteSettingScopeException(name, definition.Scope);
        }

        await store.SetAsync(name, value, currentTenant.Id, userId, cancellationToken).ConfigureAwait(false);
        await InvalidateAsync(definition, currentTenant.Id, userId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        var definition = definitions.Get(name);
        var tenantId = WriteTarget(definition);
        await store.DeleteAsync(name, tenantId, null, cancellationToken).ConfigureAwait(false);
        await InvalidateAsync(definition, tenantId, null, cancellationToken).ConfigureAwait(false);
    }

    async ValueTask<string?> ResolveAsync(MotteSettingDefinition definition, CancellationToken cancellationToken)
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

    long? WriteTarget(MotteSettingDefinition definition)
    {
        // The scope is a ceiling, not a target: the row lands at the level the caller is acting from, and a
        // caller deeper than the declaration is refused. A subject's own row is written only through
        // SetForUserAsync, so an administrator setting a preference default does not silently rewrite their
        // own row instead of the tenant-wide one.
        if (definition.Scope == MotteSettingScope.Host && currentTenant.IsAvailable)
        {
            throw new MotteSettingScopeException(definition.Name, definition.Scope);
        }

        return currentTenant.Id;
    }

    string? SubjectId(MotteSettingDefinition definition)
        => definition.Scope == MotteSettingScope.User && currentUser.IsAuthenticated ? currentUser.Id : null;

    // Name first, then the reader's scope pair. The order is what makes invalidation exact: a row at one
    // level answers every reader that falls through to it, so the write has to be able to name all of those
    // keys, and a prefix delete only cuts from the front of a key.
    string CacheKey(MotteSettingDefinition definition)
        => $"{CacheNamespace}:{definition.Name}:{TenantSegment(currentTenant.Id)}:u{SubjectId(definition) ?? "-"}";

    /// <summary>
    /// Whether a definition's value may sit in the shared cache. A sensitive one never does: the store is
    /// already the path that cannot be wrong, and a cached secret is a second copy of it in a place the
    /// row-level masking does not govern.
    /// </summary>
    bool UseCache(MotteSettingDefinition definition)
        => cache is not null && !definition.IsSensitive && CacheDuration > TimeSpan.Zero;

    static string TenantSegment(long? tenantId)
        => "t" + (tenantId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "host");

    TimeSpan CacheDuration => options.Value.CacheDuration;

    async ValueTask InvalidateAsync(
        MotteSettingDefinition definition,
        long? tenantId,
        string? userId,
        CancellationToken cancellationToken)
    {
        if (cache is null)
        {
            return;
        }

        var name = $"{CacheNamespace}:{definition.Name}";
        if (userId is not null)
        {
            // This row is read by exactly one subject in one tenant, so one key moves. A prefix would also
            // match a subject whose identifier merely starts with this one, which is the "user:1 deletes
            // user:10" mistake the key format exists to avoid.
            await cache.RemoveAsync($"{name}:{TenantSegment(tenantId)}:u{userId}", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        // A host row is the answer for every tenant and subject that has nothing closer, so changing it
        // clears that name for all of them; a tenant row is only read inside that tenant, so its own prefix
        // is enough. Cutting on the writer's own scope pair instead would leave every fall-through reader
        // serving the old value until its entry expired.
        var prefix = tenantId is null ? $"{name}:" : $"{name}:{TenantSegment(tenantId)}:";
        await cache.RemoveByPrefixAsync(prefix, cancellationToken).ConfigureAwait(false);
    }
}
