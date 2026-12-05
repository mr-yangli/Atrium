using Atrium.AspNetCore.HttpApi;

namespace Atrium.AspNetCore.Idempotency;

/// <summary>Limits and retention settings for endpoints marked with <see cref="AtriumIdempotentAttribute"/>.</summary>
/// <remarks>Bound from the <c>Atrium:Idempotency</c> configuration section.</remarks>
public sealed class AtriumIdempotencyOptions
{
    /// <summary>The request header used to carry the client-generated idempotency key.</summary>
    public const string HeaderName = "Idempotency-Key";

    /// <summary>Configuration section this type is bound from.</summary>
    public const string SectionName = "Atrium:Idempotency";

    /// <summary>Gets or sets the maximum request body size that can be fingerprinted.</summary>
    public long MaxRequestBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>Gets or sets the maximum response body size retained for replay.</summary>
    public long MaxResponseBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// How long an uncompleted claim blocks a retry. It must cover the slowest expected endpoint execution,
    /// and nothing more: the previous single knob made a crashed request lock its own key for a full day
    /// while the 409 told the client to come back in seconds.
    /// </summary>
    public TimeSpan InProgressLease { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How long a completed response stays replayable.</summary>
    public TimeSpan RetentionPeriod { get; set; } = TimeSpan.FromHours(24);

    internal bool IsValid()
        => MaxRequestBodyBytes is >= 1 and <= 64 * 1024 * 1024
            && MaxResponseBodyBytes is >= 1 and <= 64 * 1024 * 1024
            && RetentionPeriod >= TimeSpan.FromMinutes(1)
            && RetentionPeriod <= TimeSpan.FromDays(7)
            && InProgressLease >= TimeSpan.FromSeconds(1)
            && InProgressLease <= RetentionPeriod;
}
