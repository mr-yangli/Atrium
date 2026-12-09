using Microsoft.Extensions.DependencyInjection;
using Motte.MultiTenancy;
using Motte.Security;

namespace Motte.Authorization;

/// <inheritdoc />
public sealed class MotteExecutionScope(
    IMotteExecutionContext executionContext,
    ICurrentTenant currentTenant,
    IServiceProvider services) : IMotteExecutionScope
{
    /// <inheritdoc />
    public async ValueTask RunAsync(
        MotteExecutionPrincipal principal,
        long? tenantId,
        Func<CancellationToken, ValueTask> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var tenant = await ResolveTenantAsync(principal, tenantId, cancellationToken).ConfigureAwait(false);
        using (executionContext.Set(principal))
        using (currentTenant.Change(tenant))
        {
            await action(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask<T> RunAsync<T>(
        MotteExecutionPrincipal principal,
        long? tenantId,
        Func<CancellationToken, ValueTask<T>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var tenant = await ResolveTenantAsync(principal, tenantId, cancellationToken).ConfigureAwait(false);
        using (executionContext.Set(principal))
        using (currentTenant.Change(tenant))
        {
            return await action(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask RunAsync(
        MotteExecutionPrincipal principal,
        long? tenantId,
        Func<IServiceProvider, CancellationToken, ValueTask> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var tenant = await ResolveTenantAsync(principal, tenantId, cancellationToken).ConfigureAwait(false);
        using (executionContext.Set(principal))
        using (currentTenant.Change(tenant))
        {
            // Inside the tenant, not outside it: the scope is where the ORM gets built, and that is the
            // moment a per-tenant database is chosen.
            using var scope = services.CreateScope();
            await action(scope.ServiceProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask<T> RunAsync<T>(
        MotteExecutionPrincipal principal,
        long? tenantId,
        Func<IServiceProvider, CancellationToken, ValueTask<T>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var tenant = await ResolveTenantAsync(principal, tenantId, cancellationToken).ConfigureAwait(false);
        using (executionContext.Set(principal))
        using (currentTenant.Change(tenant))
        {
            using var scope = services.CreateScope();
            return await action(scope.ServiceProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    async Task<TenantInfo?> ResolveTenantAsync(
        MotteExecutionPrincipal principal,
        long? tenantId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(principal.UserId);
        if (tenantId is not { } id)
        {
            return null;
        }

        var store = services.GetService<ITenantStore>()
            ?? throw new InvalidOperationException(
                "Running work inside a tenant requires an ITenantStore; register MotteMultiTenancyModule.");
        return await store.FindByIdAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Tenant {id} is not registered or is disabled.");
    }
}
