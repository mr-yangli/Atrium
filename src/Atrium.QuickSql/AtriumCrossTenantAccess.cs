using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuickSql;
using Atrium.MultiTenancy;

namespace Atrium.QuickSql;

/// <summary>
/// Marks the current execution flow as performing reviewed cross-tenant data work.
/// </summary>
/// <remarks>
/// Read-only diagnostic surface. Persistence conventions consult it when they are attached to an assembly
/// root, and audit code can record that a statement ran outside a tenant boundary. Entering the flow is only
/// possible through <see cref="IAtriumCrossTenantScope"/>, which requires a purpose and writes an audit
/// event, so no call site can quietly opt out of isolation.
/// </remarks>
public static class AtriumCrossTenantAccess
{
    static readonly AsyncLocal<string?> Purpose = new();

    /// <summary>Gets whether the current flow is inside a reviewed cross-tenant scope.</summary>
    public static bool IsActive => Purpose.Value is not null;

    /// <summary>Gets the declared purpose, or <see langword="null"/> outside a cross-tenant scope.</summary>
    public static string? CurrentPurpose => Purpose.Value;

    internal static IDisposable Enter(string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        if (IsActive)
        {
            // Re-entering would let an inner purpose replace the audited one.
            throw new InvalidOperationException("A cross-tenant scope is already active in this flow.");
        }

        var previous = Purpose.Value;
        Purpose.Value = purpose;
        return new ChangeScope(previous);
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

            Purpose.Value = previous;
        }
    }
}
