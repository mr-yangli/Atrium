using Atrium.AspNetCore.HttpApi;

namespace Atrium.AspNetCore.Idempotency;

/// <summary>Limits and retention settings for endpoints marked with <see cref="AtriumIdempotentAttribute"/>.</summary>
public sealed class AtriumIdempotencyOptions
{
    /// <summary>The request header used to carry the client-generated idempotency key.</summary>
    public const string HeaderName = "Idempotency-Key";

    /// <summary>Gets or sets the maximum request body size that can be fingerprinted.</summary>
    public long MaxRequestBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>Gets or sets the maximum response body size retained for replay.</summary>
    public long MaxResponseBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Gets or sets how long the provider retains acquired and completed keys. The processing lease
    /// must cover the maximum expected endpoint execution time.
    /// </summary>
    public TimeSpan RetentionPeriod { get; set; } = TimeSpan.FromHours(24);

    internal bool IsValid()
        => MaxRequestBodyBytes is >= 1 and <= 64 * 1024 * 1024
            && MaxResponseBodyBytes is >= 1 and <= 64 * 1024 * 1024
            && RetentionPeriod >= TimeSpan.FromMinutes(1)
            && RetentionPeriod <= TimeSpan.FromDays(7);
}
