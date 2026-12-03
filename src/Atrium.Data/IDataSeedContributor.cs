namespace Atrium.Data;

/// <summary>Context handed to a data seed contributor.</summary>
/// <param name="Services">Scope services, with the system principal and target tenant already set.</param>
/// <param name="TenantId">Target tenant identifier, or <see langword="null"/> for the host scope.</param>
public readonly record struct DataSeedContext(IServiceProvider Services, long? TenantId);

/// <summary>Contributes initial data needed by a module.</summary>
/// <remarks>
/// Baseline contributors (<see cref="Version"/> is <see langword="null"/>) run on every migration and
/// must be idempotent by stable business key. Versioned contributors run at most once per target, and the
/// migrator records their name/version before the next run. Contributors must not overwrite values an
/// administrator has changed, and must not embed secrets; environment credentials come from deployment.
/// </remarks>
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

/// <summary>Records which versioned data seeds have already run for one database target.</summary>
/// <remarks>
/// The store is provider-neutral because the runner in <c>Atrium.Data</c> decides ordering and the
/// persistence adapter decides where the record lives. In multi-tenant setups the store must be scoped
/// to the target database, not only to the ambient tenant identifier.
/// </remarks>
public interface IDataSeedVersionStore
{
    /// <summary>Returns whether this version has completed on the current target.</summary>
    ValueTask<bool> HasExecutedAsync(string name, string version, CancellationToken cancellationToken);

    /// <summary>Marks a version as completed on the current target.</summary>
    ValueTask RecordAsync(string name, string version, CancellationToken cancellationToken);
}
