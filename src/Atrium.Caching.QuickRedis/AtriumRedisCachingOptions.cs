namespace Atrium.Caching.QuickRedis;

/// <summary>Options for the QuickRedis backed cache.</summary>
/// <remarks>
/// Bound from <c>Atrium:Caching:Redis</c>. A <see cref="ConnectionString"/> there is all a standalone
/// deployment needs; a host with another topology (replica set, sentinel, cluster) builds the client
/// itself and calls <c>AddAtriumRedisCache</c> with it.
/// </remarks>
public sealed class AtriumRedisCachingOptions
{
    /// <summary>
    /// Connection string of a standalone Redis server. When set, <see cref="AtriumCachingQuickRedisModule"/>
    /// owns the client and its connection pool is disposed with the host.
    /// </summary>
    /// <remarks>
    /// A credential inside it is a secret: keep it under <c>ConnectionStrings</c> or a protected source and
    /// leave this property for development settings.
    /// </remarks>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// The key prefix that namespaces every entry. Capacity and eviction are the server's responsibility
    /// (<c>maxmemory</c> and policy), and <see cref="IAtriumCache.ClearAsync"/> only removes keys under this
    /// prefix, so a shared database is never flushed wholesale.
    /// </summary>
    /// <remarks>
    /// Left unset, the prefix carries the entry assembly's name. A constant default would let two Atrium
    /// applications pointing at one Redis database read each other's entries — same key shape, same JSON,
    /// so one application would serve another's permission set, and either one's clear would drop the
    /// other's keys.
    /// </remarks>
    public string? KeyPrefix { get; set; }

    /// <summary>The prefix actually used, derived from the application name when unset.</summary>
    public string ResolveKeyPrefix()
        => !string.IsNullOrWhiteSpace(KeyPrefix)
            ? KeyPrefix
            : "atrium:" + (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? "app") + ":cache:";

    /// <summary>Gets or sets the SCAN page size used while removing keys by pattern.</summary>
    public int ScanPageSize { get; set; } = 500;

    /// <summary>
    /// Gets or sets whether removal batches deletes. Unlink releases memory outside the command loop, but
    /// it is unavailable on some older servers, in which case the provider falls back to DEL.
    /// </summary>
    public bool UseUnlink { get; set; } = true;

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ResolveKeyPrefix());
        if (ScanPageSize is < 10 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(nameof(ScanPageSize), ScanPageSize, "The scan page size must be between 10 and 10000.");
        }
    }
}
