using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuickSql;
using Atrium.MultiTenancy;

namespace Atrium.QuickSql;

/// <inheritdoc />
public sealed class AtriumCrossTenantScope(
    IServiceProvider services,
    ILogger<AtriumCrossTenantScope> logger) : IAtriumCrossTenantScope
{
    /// <inheritdoc />
    public async ValueTask RunAsync(
        string purpose,
        Func<IAtriumCrossTenantSession, CancellationToken, ValueTask> action,
        CancellationToken cancellationToken = default)
    {
        await RunAsync<object?>(purpose, async (session, token) =>
        {
            await action(session, token).ConfigureAwait(false);
            return null;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<T> RunAsync<T>(
        string purpose,
        Func<IAtriumCrossTenantSession, CancellationToken, ValueTask<T>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        ArgumentNullException.ThrowIfNull(action);
        if (AtriumCrossTenantAccess.IsActive)
        {
            throw new InvalidOperationException("A cross-tenant scope is already active in this flow.");
        }

        using (AtriumCrossTenantAccess.Enter(purpose))
        {
            // A cross-tenant read is a security-relevant fact, so it is recorded rather than implied.
            logger.LogWarning(
                "Cross-tenant data access started: {Purpose}. Tenant filtering and the tenant write guard are suspended.",
                purpose);
            using var scope = services.CreateScope();

            // The ORM is resolved here so its AfterBuild step sees the active flow and omits tenant rules.
            return await action(
                new Session(
                    scope.ServiceProvider.GetRequiredService<QuickSqlOrm>(),
                    scope.ServiceProvider),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask RunForTenantAsync(
        string purpose,
        TenantInfo tenant,
        Func<IAtriumCrossTenantSession, CancellationToken, ValueTask> action,
        CancellationToken cancellationToken = default)
    {
        await RunForTenantAsync<object?>(purpose, tenant, async (session, token) =>
        {
            await action(session, token).ConfigureAwait(false);
            return null;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<T> RunForTenantAsync<T>(
        string purpose,
        TenantInfo tenant,
        Func<IAtriumCrossTenantSession, CancellationToken, ValueTask<T>> action,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        ArgumentNullException.ThrowIfNull(tenant);
        ArgumentNullException.ThrowIfNull(action);
        var store = services.GetService<ITenantStore>();
        var registered = store is null
            ? tenant
            : await store.FindByIdAsync(tenant.Id, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Tenant {tenant.Id} is not registered or is disabled.");

        var currentTenant = services.GetRequiredService<ICurrentTenant>();

        // This overload deliberately does not enter the cross-tenant flow. Doing so suspended the tenant
        // filter and the write guard, which turned "act for tenant X" into unscoped host-wide access on a
        // shared database. The unscoped path is RunAsync, which logs a warning and refuses re-entry.
        logger.LogInformation(
            "Tenant-scoped data access started for tenant {TenantKey}: {Purpose}.",
            registered.Key,
            purpose);

        // Routing happens while the ORM is built, so the tenant is applied before the scope is created.
        using (currentTenant.Change(registered))
        {
            using var scope = services.CreateScope();
            return await action(
                new Session(
                    scope.ServiceProvider.GetRequiredService<QuickSqlOrm>(),
                    scope.ServiceProvider),
                cancellationToken).ConfigureAwait(false);
        }
    }

    sealed record Session(QuickSqlOrm Orm, IServiceProvider Services) : IAtriumCrossTenantSession;
}
