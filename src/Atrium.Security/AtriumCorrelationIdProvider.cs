using System.Diagnostics;

namespace Atrium.Security;

/// <inheritdoc />
/// <remarks>
/// The value lives in an <see cref="AsyncLocal{T}"/>, so a singleton instance is safe and a scope that
/// never sets an identifier still reports the one created by whatever ran first in its flow.
/// </remarks>
public sealed class AtriumCorrelationIdProvider : IAtriumCorrelationIdProvider
{
    static readonly AsyncLocal<string?> Ambient = new();

    /// <inheritdoc />
    public string CorrelationId => Ambient.Value ??= Create();

    /// <inheritdoc />
    public IDisposable Change(string? correlationId)
    {
        var previous = Ambient.Value;
        // Absent means "no opinion", not "forget it": clearing here would strand whatever this flow already
        // established, and the log entries and the audit row of one request would carry different ids.
        var normalized = string.IsNullOrWhiteSpace(correlationId) ? previous : correlationId.Trim();
        if (string.Equals(previous, normalized, StringComparison.Ordinal))
        {
            return NullScope.Instance;
        }

        Ambient.Value = normalized;
        return new ChangeScope(previous);
    }

    static string Create()
    {
        // Reusing the W3C trace identity means one id appears in logs, traces, and audit rows.
        var activity = Activity.Current;
        return activity is { Id.Length: > 0 } ? activity.Id : Guid.NewGuid().ToString("N");
    }

    sealed class ChangeScope(string? previous) : IDisposable
    {
        int _restored;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _restored, 1) != 0)
            {
                return;
            }

            Ambient.Value = previous;
        }
    }

    sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();

        public void Dispose()
        {
        }
    }
}
