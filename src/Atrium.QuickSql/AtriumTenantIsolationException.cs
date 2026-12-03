using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Atrium.QuickSql;

/// <summary>Thrown when a write would move data across tenant boundaries.</summary>
public sealed class AtriumTenantIsolationException(string message) : InvalidOperationException(message);
