namespace Motte.QuickSql;

/// <summary>Thrown when a write would move data across tenant boundaries.</summary>
public sealed class MotteTenantIsolationException(string message) : InvalidOperationException(message);
