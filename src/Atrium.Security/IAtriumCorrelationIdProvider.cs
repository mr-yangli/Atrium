namespace Atrium.Security;

/// <summary>
/// Supplies the identifier that ties audit rows, log scopes, and events to one logical operation.
/// </summary>
/// <remarks>
/// A request is not the only entry point, so the identifier is ambient rather than request-bound: HTTP
/// middleware adopts the incoming header, a message consumer adopts the causation id, and anything else
/// gets a generated value that stays stable for the rest of the flow.
/// </remarks>
public interface IAtriumCorrelationIdProvider
{
    /// <summary>
    /// The current operation's identifier. Never empty; created from the ambient tracing identity on first
    /// read so every later read in the same flow returns the same value.
    /// </summary>
    string CorrelationId { get; }

    /// <summary>
    /// Replaces the identifier for the remainder of the current flow and restores the previous value on
    /// dispose. Synchronous by design, for the same reason as tenant scopes.
    /// </summary>
    IDisposable Change(string? correlationId);
}
