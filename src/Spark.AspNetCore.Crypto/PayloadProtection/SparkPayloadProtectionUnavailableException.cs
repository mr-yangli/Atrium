namespace Spark.AspNetCore.Crypto;

/// <summary>Indicates that a configured payload-protection provider cannot safely process a request.</summary>
public sealed class SparkPayloadProtectionUnavailableException : Exception
{
    /// <summary>Creates a provider-unavailable exception without exposing provider details.</summary>
    public SparkPayloadProtectionUnavailableException()
        : base("A payload-protection provider is unavailable.")
    {
    }
}
