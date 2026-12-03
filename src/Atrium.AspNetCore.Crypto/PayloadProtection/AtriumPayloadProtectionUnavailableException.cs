namespace Atrium.AspNetCore.Crypto;

/// <summary>Indicates that a configured payload-protection provider cannot safely process a request.</summary>
public sealed class AtriumPayloadProtectionUnavailableException : Exception
{
    /// <summary>Creates a provider-unavailable exception without exposing provider details.</summary>
    public AtriumPayloadProtectionUnavailableException()
        : base("A payload-protection provider is unavailable.")
    {
    }
}
