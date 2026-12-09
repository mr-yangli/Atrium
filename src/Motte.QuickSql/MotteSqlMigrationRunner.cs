using System.Globalization;
using Microsoft.Extensions.Logging;
using QuickSql;

namespace Motte.QuickSql;

/// <summary>
/// Applies versioned SQL scripts that have not run on this database, and records what it applied.
/// </summary>
/// <remarks>
/// <para>
/// Each script and its version row commit together, so an interrupted run resumes at that script rather than
/// replaying the ones before it. That guarantee is only as strong as the store: servers that honor
/// transactional DDL (PostgreSQL, SQL Server, SQLite, Xugu, OceanBase in Oracle mode) leave nothing behind on
/// a failure, while MySQL commits DDL implicitly, so a script that fails halfway there is already partly
/// applied. The recorded checksum is what makes that case visible instead of mysterious — and a MySQL script
/// should be written to be safe to repeat.
/// </para>
/// <para>
/// A script whose text changed after it ran is refused rather than skipped. Silently ignoring the difference
/// would let two environments end up with different schemas under the same version number, which is the
/// failure mode that costs the most hours to find.
/// </para>
/// </remarks>
public sealed class MotteSqlMigrationRunner(
    QuickSqlOrm orm,
    TimeProvider timeProvider,
    ILogger<MotteSqlMigrationRunner>? logger)
{
    /// <summary>
    /// Runs every pending script and returns the applied keys, as <c>{contributor}:{version}</c>.
    /// </summary>
    /// <param name="contributors">The histories to apply, each independent of the others.</param>
    /// <param name="cancellationToken">Cancels between scripts; a running script is left to its store.</param>
    public async ValueTask<IReadOnlyList<string>> RunAsync(
        IEnumerable<IMotteSqlMigrationContributor> contributors,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contributors);
        List<string> applied = [];
        foreach (var contributor in contributors)
        {
            var ordered = Order(contributor);
            if (ordered.Count == 0)
            {
                continue;
            }

            var recorded = await orm.Select<MotteSqlMigrationRun>()
                .Where(run => run.Contributor == contributor.Name)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            var byVersion = Index(recorded, contributor.Name);

            foreach (var migration in ordered)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (byVersion.TryGetValue(migration.Version, out var done))
                {
                    if (!string.Equals(done.Checksum, migration.Checksum, StringComparison.Ordinal))
                    {
                        throw new MotteSqlMigrationException(
                            $"SQL migration '{contributor.Name}:{migration.Version}' ({migration.Name}) changed after it "
                            + $"was applied at {done.AppliedAt:o} UTC. Stored checksum {done.Checksum}, "
                            + "current checksum " + migration.Checksum + ". Revert the script or add a new version "
                            + "that undoes it; editing history leaves this database and every other one apart.");
                    }

                    continue;
                }

                try
                {
                    await ApplyAsync(contributor.Name, migration, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // Which script stopped the run is the first thing an operator needs, and the store error alone
                    // does not say it. The original stays as the inner exception with its own detail.
                    throw new InvalidOperationException(
                        $"SQL migration '{contributor.Name}:{migration.Version}' ({migration.Name}) failed: "
                        + exception.Message,
                        exception);
                }

                applied.Add($"{contributor.Name}:{migration.Version}");
            }
        }

        return applied;
    }

    async Task ApplyAsync(
        string contributor,
        MotteSqlMigration migration,
        CancellationToken cancellationToken)
    {
        var started = timeProvider.GetUtcNow();
        using var transaction = orm.BeginTransaction();

        // One statement per command: some servers run only the first statement of a batched command, which
        // would record a migration as applied while half of its work never happened. See MotteSqlScript.
        foreach (var statement in MotteSqlScript.SplitStatements(migration.Sql))
        {
            await orm.Ado.ExecuteNonQueryAsync(statement, null, cancellationToken).ConfigureAwait(false);
        }
        await orm.Insert(new MotteSqlMigrationRun
        {
            Id = Key(contributor, migration.Version),
            // Not truncated: Order refused anything longer than these columns, and the next run looks the row
            // up by these two strings.
            Contributor = contributor,
            Version = migration.Version,
            Name = Truncate(migration.Name, 256),
            Checksum = migration.Checksum,
            AppliedAt = started.UtcDateTime,
            DurationMilliseconds = (int)Math.Max(0, (timeProvider.GetUtcNow() - started).TotalMilliseconds),
            MachineName = Truncate(Environment.MachineName, 128),
        }).ExecuteAffrowsAsync(cancellationToken).ConfigureAwait(false);
        transaction.Commit();

        logger?.LogInformation(
            "Applied SQL migration {Contributor}:{Version} ({Name}) in {Duration} ms.",
            contributor,
            migration.Version,
            migration.Name,
            (int)(timeProvider.GetUtcNow() - started).TotalMilliseconds);
    }

    /// <summary>Stable identity for one script in one history, so contributors may reuse a version number.</summary>
    internal static string Key(string contributor, string version)
        => MotteSqlMigration.ComputeChecksum($"{contributor}:{version}");

    static IReadOnlyList<MotteSqlMigration> Order(IMotteSqlMigrationContributor contributor)
    {
        var migrations = contributor.GetMigrations()
            ?? throw new InvalidOperationException($"SQL migration contributor '{contributor.Name}' returned null.");
        var duplicates = migrations
            .GroupBy(static migration => migration.Version, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);

        if (duplicates is not null)
        {
            throw new MotteSqlMigrationException(
                $"'{contributor.Name}' declares version '{duplicates.Key}' more than once. A version is the order and "
                + "the identity of a script; two scripts cannot share it.");
        }

        // Contributor and version are how the next run finds its own row back, and both columns are bounded.
        // Truncating them on the way in would store a value that matches nothing: the following run would not
        // recognise its history, re-apply the script, and then collide with the primary key computed from the
        // untruncated pair — a database stuck with no way forward except by hand. Refusing at the source is
        // the only ordering that leaves the history trustworthy.
        if (contributor.Name.Length > ContributorLength || migrations.Any(static m => m.Version.Length > VersionLength))
        {
            throw new MotteSqlMigrationException(
                "SQL migration contributor '" + contributor.Name + "' uses an identifier longer than the "
                + $"{ContributorLength}-character contributor or {VersionLength}-character version column. Shorten the "
                + "contributor name or the script version; the recorded row has to match the script that wrote it.");
        }

        return [.. migrations.OrderBy(static migration => migration.Version, VersionComparer.Instance)];
    }

    const int ContributorLength = 128;
    const int VersionLength = 64;

    static Dictionary<string, MotteSqlMigrationRun> Index(IEnumerable<MotteSqlMigrationRun> recorded, string contributor)
    {
        var byVersion = new Dictionary<string, MotteSqlMigrationRun>(StringComparer.Ordinal);
        foreach (var run in recorded)
        {
            if (byVersion.TryAdd(run.Version, run))
            {
                continue;
            }

            // Two rows for one version means the history itself is untrustworthy, and which script "ran" is
            // not something to guess at.
            throw new MotteSqlMigrationException(
                $"'{contributor}' has more than one recorded run for version '{run.Version}' in this database "
                + $"({byVersion[run.Version].Checksum} and {run.Checksum}). Repair the row before migrating again.");
        }

        return byVersion;
    }

    /// <summary>
    /// Compares versions segment by segment, numerically where both sides are numbers.
    /// </summary>
    /// <remarks>
    /// Plain ordinal comparison puts <c>10</c> before <c>2</c>, which would apply a later script first; a
    /// hand-written script sequence is normally <c>0001</c>, <c>0002</c> … <c>0010</c> or dotted, and both
    /// need to sort the way the author meant.
    /// </remarks>
    internal static int CompareVersions(string left, string right)
    {
        var leftParts = Split(left);
        var rightParts = Split(right);
        for (var index = 0; index < Math.Max(leftParts.Length, rightParts.Length); index++)
        {
            if (index >= leftParts.Length)
            {
                return -1;
            }

            if (index >= rightParts.Length)
            {
                return 1;
            }

            var a = leftParts[index];
            var b = rightParts[index];
            var order = string.CompareOrdinal(a, b);
            if (long.TryParse(a, NumberStyles.Integer, CultureInfo.InvariantCulture, out var leftValue)
                && long.TryParse(b, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rightValue))
            {
                order = leftValue.CompareTo(rightValue);
            }

            if (order != 0)
            {
                return order;
            }
        }

        return 0;

        static string[] Split(string version)
            => version.Split(Delimiters, StringSplitOptions.RemoveEmptyEntries);
    }

    static readonly char[] Delimiters = ['.', '-', '_', ' '];

    static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    sealed class VersionComparer : IComparer<string>
    {
        internal static readonly VersionComparer Instance = new();

        public int Compare(string? left, string? right)
            => CompareVersions(left ?? string.Empty, right ?? string.Empty);
    }
}
