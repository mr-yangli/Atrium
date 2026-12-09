using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Motte.Conventions;

namespace Motte.QuickSql;

/// <summary>
/// Reads a module's SQL scripts from its own embedded resources, so a deployment carries its schema history
/// inside the assembly that needs it.
/// </summary>
/// <remarks>
/// <para>
/// Naming is the contract: <c>{RootNamespace}.{Folder}.{Version}__{Name}.sql</c>, produced by putting
/// <c>Migrations/0007_add_widget_index.sql</c> in the project as an <c>EmbeddedResource</c>. Nothing is
/// discovered from the file system, because a published single-file deployment has no directory to look in
/// and a container image has one that the operator cannot inspect after the fact.
/// </para>
/// <para>
/// Scripts are read on every run rather than cached: they are small, the list is short, and a cached copy
/// would survive nothing a hot reload changes anyway.
/// </para>
/// </remarks>
/// <remarks>
/// The class is excluded from the convention scan on purpose: it needs the assembly it reads, which only the
/// registration call knows. Left discoverable, every host referencing this package would get an unbuildable
/// contributor and the migration entry would fail while listing histories.
/// </remarks>
[MotteRegisterServices(Ignore = true)]
public sealed class EmbeddedSqlMigrationContributor(Assembly assembly, string folder = "Migrations")
    : IMotteSqlMigrationContributor
{
    /// <summary>Separator between the version and the label in a script file name.</summary>
    public const string VersionSeparator = "__";

    readonly Assembly assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));

    /// <inheritdoc />
    public string Name => assembly.GetName().Name ?? "Application";

    /// <inheritdoc />
    public IReadOnlyList<MotteSqlMigration> GetMigrations()
    {
        // The folder has to be a whole dotted segment, at the front as well as in the middle: an assembly
        // built with an empty root namespace names its resources "Migrations.0001__x.sql", and anchoring on
        // ".Migrations." alone drops every script there without a word of complaint — the worst way for a
        // migration list to be wrong, because the run reports success.
        var segment = folder + ".";
        var migrations = new List<MotteSqlMigration>();
        foreach (var resourceName in assembly.GetManifestResourceNames())
        {
            var at = resourceName.IndexOf(segment, StringComparison.Ordinal);
            if (!resourceName.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)
                || at < 0
                || (at != 0 && resourceName[at - 1] != '.'))
            {
                continue;
            }

            // The resource name is namespace-qualified, so only the last dotted segment before the extension
            // is the file name: "Orders.Api.Migrations.0007__add_index.sql" → "0007__add_index".
            var withoutExtension = resourceName[..^4];
            var stem = withoutExtension[(withoutExtension.LastIndexOf('.') + 1)..];
            var split = stem.IndexOf(VersionSeparator, StringComparison.Ordinal);
            if (split <= 0)
            {
                throw new InvalidOperationException(
                    $"Embedded SQL migration '{resourceName}' is not named correctly. "
                    + $"Expected {{Version}}{VersionSeparator}{{Description}}.sql, for example 0007{VersionSeparator}add_widget_index.sql.");
            }

            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Embedded resource '{resourceName}' could not be opened.");
            using var reader = new StreamReader(stream);
            var sql = reader.ReadToEnd();
            if (string.IsNullOrWhiteSpace(sql))
            {
                throw new InvalidOperationException($"Embedded SQL migration '{resourceName}' is empty.");
            }

            migrations.Add(new MotteSqlMigration(
                stem[..split],
                stem[(split + VersionSeparator.Length)..].Replace('_', ' '),
                sql,
                MotteSqlMigration.ComputeChecksum(sql)));
        }

        return migrations;
    }
}
