using System.Security.Claims;

namespace Atrium.Security;

/// <summary>Holds the execution principal for the current flow.</summary>
public interface IAtriumExecutionContext
{
    /// <summary>Gets the principal set by trusted host code, or <see langword="null"/> in a normal request.</summary>
    AtriumExecutionPrincipal? Principal { get; }

    /// <summary>
    /// Sets the principal for the remainder of the current flow and restores the previous value on
    /// dispose. Synchronous by design, for the same reason as tenant scopes.
    /// </summary>
    IDisposable Set(AtriumExecutionPrincipal? principal);
}
