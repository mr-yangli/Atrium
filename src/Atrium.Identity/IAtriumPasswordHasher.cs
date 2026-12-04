namespace Atrium.Identity;

/// <summary>
/// PBKDF2-SHA256 password digests with the work factor stored inside the digest.
/// </summary>
/// <remarks>
/// <para>
/// The format is <c>pbkdf2-sha256;{version};{iterations};{salt};{digest}</c> with base64 payload segments.
/// Storing the iteration count per row means a parameter increase never invalidates an existing password,
/// and the value can be raised without a migration.
/// </para>
/// <para>
/// This is deliberately a standard construction rather than a framework-designed scheme, and it is not
/// an identity provider: it only turns a password into a verifiable digest.
/// </para>
/// </remarks>
public interface IAtriumPasswordHasher
{
    /// <summary>Hashes a password with the configured work factor.</summary>
    string Hash(string password);

    /// <summary>Verifies a password against a stored digest in constant time.</summary>
    AtriumPasswordVerifyResult Verify(string password, string storedHash);

    /// <summary>
    /// A digest of an unreachable password, produced with the configured work factor. Credential paths
    /// verify against it when the account does not exist, so an unknown name and a wrong password cost the
    /// same and the difference cannot be used to enumerate accounts.
    /// </summary>
    string DummyHash { get; }
}
