using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuickSql;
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
    /// Same as <see cref="RunAsync(string,Func{IAtriumCrossTenantSession,CancellationToken,ValueTask},CancellationToken)"/>,
    /// but routed to one tenant's dedicated database. The tenant must exist in the registered tenant store.
    /// </summary>
    ValueTask RunForTenantAsync(
        string purpose,
        TenantInfo tenant,
        Func<IAtriumCrossTenantSession, CancellationToken, ValueTask> action,
        CancellationToken cancellationToken = default);
}
