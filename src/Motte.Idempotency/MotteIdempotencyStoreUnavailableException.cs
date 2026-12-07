namespace Motte.Idempotency;

/// <summary>Indicates that the idempotency store cannot safely acquire or persist a key.</summary>
public sealed class MotteIdempotencyStoreUnavailableException : Exception
{
    /// <summary>Creates a store-unavailable exception.</summary>
    public MotteIdempotencyStoreUnavailableException()
        : base("The idempotency store is unavailable.")
    {
    }

    /// <summary>Creates a store-unavailable exception with provider diagnostics.</summary>
    /// <param name="message">Safe diagnostic message.</param>
    /// <param name="innerException">Underlying failure, kept server-side.</param>
    public MotteIdempotencyStoreUnavailableException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
