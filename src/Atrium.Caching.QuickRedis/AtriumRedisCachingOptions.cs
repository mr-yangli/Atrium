namespace Atrium.Caching.QuickRedis;

/// <summary>Options for the QuickRedis backed cache.</summary>
public sealed class AtriumRedisCachingOptions
{
    /// <summary>
    /// Gets or sets the key prefix that namespaces every entry. Capacity and eviction are the server's
    /// responsibility (<c>maxmemory</c> and policy), and <see cref="IAtriumCache.ClearAsync"/> only removes
    /// keys under this prefix, so a shared database is never flushed wholesale.
    /// </summary>
    public string KeyPrefix { get; set; } = "atrium:cache:";

    /// <summary>Gets or sets the SCAN page size used while removing keys by pattern.</summary>
    public int ScanPageSize { get; set; } = 500;

    /// <summary>
    /// Gets or sets whether removal batches deletes. Unlink releases memory outside the command loop, but
    /// it is unavailable on some older servers, in which case the provider falls back to DEL.
    /// </summary>
    public bool UseUnlink { get; set; } = true;

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(KeyPrefix);
        if (ScanPageSize is < 10 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(nameof(ScanPageSize), ScanPageSize, "The scan page size must be between 10 and 10000.");
        }
    }
}
