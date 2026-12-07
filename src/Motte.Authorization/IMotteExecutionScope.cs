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
}
