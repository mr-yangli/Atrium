namespace Atrium.Caching;

/// <summary>A cached value, allowing <see langword="null"/> and default values to be stored.</summary>
/// <param name="Value">The cached value.</param>
public sealed record AtriumCacheEntry<T>(T? Value);
