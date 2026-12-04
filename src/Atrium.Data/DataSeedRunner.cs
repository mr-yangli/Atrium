namespace Atrium.Data;

/// <summary>Runs seed contributors in the order their modules were registered.</summary>
/// <remarks>
/// DI registration order follows module dependency order, so a module that contributes a referenced row
/// runs before the module that depends on it. Versioned seeds are skipped once their record exists; a
/// failure prevents the record, which makes a retry possible.
/// </remarks>
public sealed class DataSeedRunner(IDataSeedVersionStore versions)
{
    /// <summary>Runs all contributors against one database target and returns how many actually ran.</summary>
    public async ValueTask<int> RunAsync(
        IEnumerable<IDataSeedContributor> contributors,
        DataSeedContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contributors);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var executed = 0;
        foreach (var contributor in contributors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentException.ThrowIfNullOrWhiteSpace(contributor.Name);
            if (contributor.Version is { } version)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(version);
            }

            var key = $"{contributor.Name}:{contributor.Version ?? "baseline"}";
            // Upper-cased for the duplicate check because the record table folds casing under the default
            // MySQL collation, where two contributors differing only by case would look like one.
            if (!seen.Add(key.ToUpperInvariant()))
            {
                throw new InvalidOperationException($"Data seed '{key}' is registered more than once.");
            }

            if (contributor.Version is { } recordedVersion
                && await versions.HasExecutedAsync(contributor.Name, recordedVersion, cancellationToken)
                    .ConfigureAwait(false))
            {
                continue;
            }

            await contributor.SeedAsync(context, cancellationToken).ConfigureAwait(false);
            executed++;

            if (contributor.Version is { } completedVersion)
            {
                await versions.RecordAsync(contributor.Name, completedVersion, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        return executed;
    }
}
