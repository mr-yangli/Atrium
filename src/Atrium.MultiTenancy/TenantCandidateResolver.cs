using System.Globalization;

namespace Atrium.MultiTenancy;

/// <summary>Maps a client or token supplied tenant value onto a registered tenant.</summary>
public static class TenantCandidateResolver
{
    /// <summary>
    /// Resolves a candidate as a tenant key first, then as a numeric tenant identifier.
    /// Returns <see langword="null"/> when the value matches no enabled tenant.
    /// </summary>
    public static async ValueTask<TenantInfo?> ResolveAsync(
        ITenantStore store,
        string? candidate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return null;
        }

        var value = candidate.Trim();
        var byKey = await store.FindByKeyAsync(value, cancellationToken).ConfigureAwait(false);
        if (byKey is not null)
        {
            return byKey;
        }

        return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
            ? await store.FindByIdAsync(id, cancellationToken).ConfigureAwait(false)
            : null;
    }
}
