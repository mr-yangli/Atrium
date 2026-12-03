using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuickSql;
using Atrium.MultiTenancy;

namespace Atrium.QuickSql;

/// <summary>
/// Marks the current execution flow as performing reviewed cross-tenant data work.
/// </summary>
/// <remarks>
/// Read-only diagnostic surface. Persistence conventions consult it when they are attached to an assembly
/// root, and audit code can record that a statement ran outside a tenant boundary. Entering the flow is only
/// possible through <see cref="IAtriumCrossTenantScope"/>, which requires a purpose and writes an audit
/// event, so no call site can quietly opt out of isolation.
/// </remarks>
public static class AtriumCrossTenantAccess
{
    static readonly AsyncLocal<string?> Purpose = new();

    /// <summary>Gets whether the current flow is inside a reviewed cross-tenant scope.</summary>
    public static bool IsActive => Purpose.Value is not null;

    /// <summary>Gets the declared purpose, or <see langword="null"/> outside a cross-tenant scope.</summary>
    public static string? CurrentPurpose => Purpose.Value;

    internal static IDisposable Enter(string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        if (IsActive)
        {
            // Re-entering would let an inner purpose replace the audited one.
            throw new InvalidOperationException("A cross-tenant scope is already active in this flow.");
        }

        var previous = Purpose.Value;
        Purpose.Value = purpose;
        return new ChangeScope(previous);
    }

    sealed class ChangeScope(string? previous) : IDisposable
    {
        int _restored;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _restored, 1) != 0)
            {
                return;
            }

            Purpose.Value = previous;
        }
    }
}

/// <summary>Services handed to cross-tenant work: an assembly root built without tenant restrictions.</summary>
public interface IAtriumCrossTenantSession
{
    /// <summary>Gets the ORM instance used for this cross-tenant work.</summary>
    QuickSqlOrm Orm { get; }

    /// <summary>Gets the scope services, so a module context can be resolved for the same root.</summary>
    IServiceProvider Services { get; }
}

/// <summary>
/// Explicit, audited entry point for data work that must cross tenant boundaries.
/// </summary>
/// <remarks>
/// <para>
/// The framework's tenant filter is mandatory and application code cannot switch it off — that is the
/// point of it. Host administration, provisioning, and migration legitimately need to see more than one
/// tenant, and this is the reviewed path: a purpose is required, a warning is logged, and the work runs on
/// a dedicated dependency injection scope whose ORM was built with neither the tenant filter nor the
/// tenant write guard attached.
/// </para>
/// <para>
/// Use the narrowest scope possible, and keep the returned ORM inside it: an ordinary request scope still
/// carries its filters, and this session's root is not interchangeable with one.
/// </para>
/// </remarks>
public interface IAtriumCrossTenantScope
{
    /// <summary>Runs work with tenant filtering and the tenant write guard suspended.</summary>
    /// <param name="purpose">Short reason recorded in the audit log, such as <c>tenant-provisioning</c>.</param>
    /// <param name="action">Work to run against the cross-tenant session.</param>
    /// <param name="cancellationToken">Token governing the work.</param>
    ValueTask RunAsync(
        string purpose,
        Func<IAtriumCrossTenantSession, CancellationToken, ValueTask> action,
        CancellationToken cancellationToken = default);

    /// <summary>Runs work and returns its result.</summary>
    ValueTask<T> RunAsync<T>(
        string purpose,
        Func<IAtriumCrossTenantSession, CancellationToken, ValueTask<T>> action,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Same as <see cref="RunAsync(string,Func{IAtriumCrossTenantSession,CancellationToken,ValueTask},CancellationToken)"/>,
    /// but routed to one tenant's dedicated database. The tenant must exist in the registered tenant store.
    /// </summary>
    ValueTask RunForTenantAsync(
        string purpose,
        TenantInfo tenant,
        Func<IAtriumCrossTenantSession, CancellationToken, ValueTask> action,
        CancellationToken cancellationToken = default);
}

/// <inheritdoc />
public sealed class AtriumCrossTenantScope(
    IServiceProvider services,
    ILogger<AtriumCrossTenantScope> logger) : IAtriumCrossTenantScope
{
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

    async ValueTask<T> RunForTenantAsync<T>(
        string purpose,
        TenantInfo tenant,
        Func<IAtriumCrossTenantSession, CancellationToken, ValueTask<T>> action,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        var store = services.GetService<ITenantStore>();
        var registered = store is null
            ? tenant
            : await store.FindByIdAsync(tenant.Id, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Tenant {tenant.Id} is not registered or is disabled.");

        var currentTenant = services.GetRequiredService<ICurrentTenant>();

        // Routing happens while the ORM is built, so the tenant is applied before the scope is created.
        using (currentTenant.Change(registered))
        {
            logger.LogWarning(
                "Cross-tenant data access started for tenant {TenantKey}: {Purpose}.",
                registered.Key,
                purpose);
            return await RunAsync(purpose, action, cancellationToken).ConfigureAwait(false);
        }
    }

    sealed record Session(QuickSqlOrm Orm, IServiceProvider Services) : IAtriumCrossTenantSession;
}
