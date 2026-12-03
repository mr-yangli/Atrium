using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using Atrium.MultiTenancy;

namespace Atrium.QuickSql;

/// <summary>
/// Snowflake identifiers for the persistence layer.
/// </summary>
/// <remarks>
/// One generator per process, keyed by the deployment's worker identifier: two generators sharing a worker
/// identifier can produce the same identifier, which is why this is registered once rather than per module.
/// </remarks>
public sealed class QuickIdGenerator : Atrium.Id.IAtriumIdGenerator
{
    readonly global::QuickId.SnowflakeIdGenerator _generator;

    /// <summary>Creates a generator for one worker identifier, unique across active processes.</summary>
    public QuickIdGenerator(int workerId) => _generator = new global::QuickId.SnowflakeIdGenerator(workerId);

    /// <inheritdoc />
    public long NextId() => _generator.NextId();
}
