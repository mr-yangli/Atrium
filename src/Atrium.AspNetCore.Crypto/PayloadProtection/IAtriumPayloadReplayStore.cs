namespace Atrium.AspNetCore.Crypto;

/// <summary>Atomically records protected request identifiers until their acceptance window expires.</summary>
public interface IAtriumPayloadReplayStore
{
    /// <summary>
    /// Atomically inserts a replay key if it has not already been registered.
    /// Implementations must provide shared, atomic storage when the application runs on multiple nodes.
    /// </summary>
    /// <param name="replayKey">A key-scoped request identifier; it is not secret.</param>
    /// <param name="expiresAt">The latest time the corresponding request could be accepted.</param>
    /// <param name="cancellationToken">A token used to cancel the storage operation.</param>
    /// <returns><see langword="true"/> if inserted; otherwise the request is a replay.</returns>
    /// <exception cref="AtriumPayloadProtectionUnavailableException">
    /// The replay store is unavailable and replay protection cannot be guaranteed.
    /// </exception>
    ValueTask<bool> TryRegisterAsync(
        string replayKey,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default);
}
