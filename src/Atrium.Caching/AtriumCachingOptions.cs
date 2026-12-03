namespace Atrium.Caching;

/// <summary>Bounds for the default in-memory cache.</summary>
public sealed class AtriumCachingOptions
{
    /// <summary>
    /// Gets or sets the maximum number of live entries. The cache drops expired entries first and then
    /// the entries that expire soonest, so a hot key set stays predictable instead of growing without limit.
    /// </summary>
    public int SizeLimit { get; set; } = 8192;

    /// <summary>Gets or sets how often expired entries are swept even without writes.</summary>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromMinutes(1);

    internal void Validate()
    {
        if (SizeLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(SizeLimit), SizeLimit, "The cache size limit must be positive.");
        }

        if (SweepInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(SweepInterval), null, "The cache sweep interval must be positive.");
        }
    }
}
