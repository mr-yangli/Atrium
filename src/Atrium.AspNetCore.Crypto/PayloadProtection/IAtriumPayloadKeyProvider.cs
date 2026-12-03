namespace Atrium.AspNetCore.Crypto;

/// <summary>Resolves an application-managed symmetric key by its public key identifier.</summary>
public interface IAtriumPayloadKeyProvider
{
    /// <summary>
    /// Gets a 128-, 192-, or 256-bit AES key, or <see langword="null"/> when the identifier is unknown.
    /// The returned memory is copied immediately by the payload middleware.
    /// </summary>
    /// <param name="keyId">The non-secret key identifier supplied by the client.</param>
    /// <param name="cancellationToken">A token used to cancel key lookup.</param>
    /// <returns>The key material, or <see langword="null"/> when the key is not recognized.</returns>
    /// <exception cref="AtriumPayloadProtectionUnavailableException">
    /// The key source is temporarily unavailable and the request cannot be processed safely.
    /// </exception>
    ValueTask<ReadOnlyMemory<byte>?> GetKeyAsync(
        string keyId,
        CancellationToken cancellationToken = default);
}
