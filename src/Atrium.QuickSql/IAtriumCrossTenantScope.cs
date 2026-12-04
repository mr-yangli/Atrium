using Atrium.MultiTenancy;

namespace Atrium.QuickSql;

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
    /// Runs work scoped to one tenant: the tenant filter and the write guard stay in force, so only that
    /// tenant's rows are reachable, and a dedicated database is selected when the tenant has one. The tenant
    /// must exist in the registered tenant store.
    /// </summary>
    /// <remarks>
    /// This is not the unscoped escape hatch. Suspending isolation is what
    /// <see cref="RunAsync(string,Func{IAtriumCrossTenantSession,CancellationToken,ValueTask},CancellationToken)"/>
    /// is for, and it says so in the log; naming this one "cross tenant" while it kept the filter would have
    /// been the other way round, so the distinction is written here rather than inferred from the name.
    /// </remarks>
    ValueTask RunForTenantAsync(
        string purpose,
        TenantInfo tenant,
        Func<IAtriumCrossTenantSession, CancellationToken, ValueTask> action,
        CancellationToken cancellationToken = default);

    /// <summary>Runs tenant-scoped work and returns its result.</summary>
    ValueTask<T> RunForTenantAsync<T>(
        string purpose,
        TenantInfo tenant,
        Func<IAtriumCrossTenantSession, CancellationToken, ValueTask<T>> action,
        CancellationToken cancellationToken = default);
}
