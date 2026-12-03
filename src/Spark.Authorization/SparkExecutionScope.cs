using Microsoft.Extensions.DependencyInjection;
using Spark.MultiTenancy;
using Spark.Security;

namespace Spark.Authorization;

/// <summary>
/// Runs work as an explicit subject and inside an explicit tenant.
/// </summary>
/// <remarks>
/// Background work has no request principal, and a queued message must not inherit whoever happened to
/// enqueue it. A job, consumer, or seed run therefore declares its subject here, which is what the
/// authorization and audit paths observe.
/// </remarks>
public interface ISparkExecutionScope
{
    /// <summary>Runs the action as the given principal inside the given tenant scope.</summary>
    /// <param name="principal">Subject the work acts as.</param>
    /// <param name="tenantId">
    /// Tenant to enter, or <see langword="null"/> to run as the host. The tenant is looked up in the
    /// registered tenant store, so an unknown identifier fails instead of running unscoped.
    /// </param>
    /// <param name="action">Work to run.</param>
    /// <param name="cancellationToken">Token governing the scope and the work.</param>
    ValueTask RunAsync(
        SparkExecutionPrincipal principal,
        long? tenantId,
        Func<CancellationToken, ValueTask> action,
        CancellationToken cancellationToken = default);

    /// <summary>Runs the action and returns its result.</summary>
    ValueTask<T> RunAsync<T>(
        SparkExecutionPrincipal principal,
        long? tenantId,
        Func<CancellationToken, ValueTask<T>> action,
        CancellationToken cancellationToken = default);
}

/// <inheritdoc />
public sealed class SparkExecutionScope(
    ISparkExecutionContext executionContext,
    ICurrentTenant currentTenant,
    IServiceProvider services) : ISparkExecutionScope
{
    /// <inheritdoc />
    public async ValueTask RunAsync(
        SparkExecutionPrincipal principal,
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
        SparkExecutionPrincipal principal,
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
        SparkExecutionPrincipal principal,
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
                "Running work inside a tenant requires an ITenantStore; register SparkMultiTenancyModule.");
        return await store.FindByIdAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Tenant {id} is not registered or is disabled.");
    }
}
