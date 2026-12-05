using System.Security.Claims;

namespace Atrium.Security;

/// <summary>Holds the execution principal for the current flow.</summary>
public interface IAtriumExecutionContext
{
    /// <summary>Gets the principal set by trusted host code, or <see langword="null"/> in a normal request.</summary>
    AtriumExecutionPrincipal? Principal { get; }

    /// <summary>
    /// Gets the principal as a claims identity, or <see langword="null"/> when no principal is set.
    /// </summary>
    /// <remarks>
    /// Reading identity facts goes through this rather than through
    /// <see cref="AtriumExecutionPrincipal.ToIdentity"/>, because the latter builds a new identity on every
    /// call and a single write stamps that identity into several columns. The framework's own
    /// implementation builds it once per <see cref="Set"/>; a custom implementation that does not override
    /// this member still works, just without that saving.
    /// </remarks>
    ClaimsIdentity? Identity => Principal?.ToIdentity();

    /// <summary>
    /// Sets the principal for the remainder of the current flow and restores the previous value on
    /// dispose. Synchronous by design, for the same reason as tenant scopes.
    /// </summary>
    IDisposable Set(AtriumExecutionPrincipal? principal);
}
