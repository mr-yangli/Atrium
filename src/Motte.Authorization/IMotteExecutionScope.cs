using Motte.Security;

namespace Motte.Authorization;

/// <summary>
/// Runs work as an explicit subject and inside an explicit tenant.
/// </summary>
/// <remarks>
/// Background work has no request principal, and a queued message must not inherit whoever happened to
/// enqueue it. A job, consumer, or seed run therefore declares its subject here, which is what the
/// authorization and audit paths observe.
/// </remarks>
public interface IMotteExecutionScope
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
        MotteExecutionPrincipal principal,
        long? tenantId,
        Func<CancellationToken, ValueTask> action,
        CancellationToken cancellationToken = default);

    /// <summary>Runs the action and returns its result.</summary>
    ValueTask<T> RunAsync<T>(
        MotteExecutionPrincipal principal,
        long? tenantId,
        Func<CancellationToken, ValueTask<T>> action,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs the action inside the given tenant, handing it a service provider from a scope created
    /// <em>after</em> the tenant was entered.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A tenant on its own database is routed when that scope's ORM is first built, so the order decides
    /// which connection a write lands on. Resolving a repository from an enclosing scope and then entering
    /// a tenant here keeps the earlier connection — the rows go to whatever database was ambient before.
    /// This overload removes the ordering trap by owning the scope, the way the cross-tenant session does.
    /// </para>
    /// <para>
    /// The price is boundary ownership: a new scope is a new unit of work, so these writes do not join one
    /// the caller already opened. When there is no per-tenant routing to get wrong, the overloads above
    /// take only a cancellation token and run inside the caller's own scope and boundary.
    /// </para>
    /// </remarks>
    ValueTask RunAsync(
        MotteExecutionPrincipal principal,
        long? tenantId,
        Func<IServiceProvider, CancellationToken, ValueTask> action,
        CancellationToken cancellationToken = default);

    /// <summary>Runs the action inside the given tenant and returns its result.</summary>
    ValueTask<T> RunAsync<T>(
        MotteExecutionPrincipal principal,
        long? tenantId,
        Func<IServiceProvider, CancellationToken, ValueTask<T>> action,
        CancellationToken cancellationToken = default);
}
