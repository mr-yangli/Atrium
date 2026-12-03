namespace Atrium.Data;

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
