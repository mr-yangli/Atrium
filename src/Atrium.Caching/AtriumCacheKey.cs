using System.Globalization;
using System.Text;

namespace Atrium.Caching;

/// <summary>Builds collision-resistant cache keys from bounded, typed segments.</summary>
public static class AtriumCacheKey
{
    /// <summary>Segment separator used by <see cref="Build"/>.</summary>
    public const char Separator = ':';

    const string EscapedSeparator = "%3A";
    const string EscapedPercent = "%25";

    /// <summary>
    /// Combines an area, a name, and value segments into <c>area:name:segment</c> form.
    /// </summary>
    /// <remarks>
    /// String segments are escaped so a value containing the separator cannot forge an extra segment.
    /// A <see langword="null"/> segment becomes <c>-</c>, which keeps host-scope keys distinct from
    /// tenant-scope keys instead of silently collapsing them.
    /// </remarks>
    public static string Build(string area, string name, params ReadOnlySpan<object?> segments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(area);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ValidateSegment(area);
        ValidateSegment(name);

        var builder = new StringBuilder(area.Length + name.Length + 2 + (segments.Length * 8));
        builder.Append(area).Append(Separator).Append(name);
        foreach (var segment in segments)
        {
            builder.Append(Separator).Append(Format(segment));
        }

        return builder.ToString();
    }

    static string Format(object? segment) => segment switch
    {
        null => "-",
        string text => Escape(text),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => segment.ToString() ?? "-",
    };

    static string Escape(string text)
        => text.Contains('%') || text.Contains(Separator, StringComparison.Ordinal)
            ? text.Replace("%", EscapedPercent, StringComparison.Ordinal).Replace(":", EscapedSeparator, StringComparison.Ordinal)
            : text;

    static void ValidateSegment(string value)
    {
        if (value.Contains(Separator, StringComparison.Ordinal))
        {
            throw new ArgumentException("Cache key areas and names cannot contain the separator.", nameof(value));
        }
    }
}
