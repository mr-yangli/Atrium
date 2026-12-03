using Atrium.Conventions;
using Microsoft.Extensions.DependencyInjection;

namespace Atrium.Data;

/// <summary>Contributes initial data needed by a module.</summary>
/// <remarks>
/// Baseline contributors (<see cref="Version"/> is <see langword="null"/>) run on every migration and
/// must be idempotent by stable business key. Versioned contributors run at most once per target, and the
/// migrator records their name/version before the next run. Contributors must not overwrite values an
/// administrator has changed, and must not embed secrets; environment credentials come from deployment.
/// </remarks>
[AtriumCollectionContract(ServiceLifetime.Scoped)]
public interface IDataSeedContributor
{
    /// <summary>Stable identifier used in logs and version records.</summary>
    string Name { get; }

    /// <summary>
    /// Version of a one-time data fix, or <see langword="null"/> for a repeatable baseline seed.
    /// </summary>
    string? Version { get; }

    /// <summary>Writes the seed data using the supplied scope.</summary>
    ValueTask SeedAsync(DataSeedContext context, CancellationToken cancellationToken);
}
