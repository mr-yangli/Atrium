using Microsoft.Extensions.DependencyInjection;
using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <inheritdoc />
public sealed class AtriumExecutionScope(
    IAtriumExecutionContext executionContext,
    ICurrentTenant currentTenant,
    IServiceProvider services) : IAtriumExecutionScope
{
    /// <inheritdoc />
    public async ValueTask RunAsync(
        AtriumExecutionPrincipal principal,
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
        AtriumExecutionPrincipal principal,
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

    async Task<TenantInfo?> ResolveTenantAsync(
        AtriumExecutionPrincipal principal,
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
                "Running work inside a tenant requires an ITenantStore; register AtriumMultiTenancyModule.");
        return await store.FindByIdAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Tenant {id} is not registered or is disabled.");
    }
}
