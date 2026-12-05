using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Atrium.Conventions;

namespace Atrium.QuickSql;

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
[AtriumRegisterServices(Ignore = true)]
public sealed class EmbeddedSqlMigrationContributor(Assembly assembly, string folder = "Migrations")
    : IAtriumSqlMigrationContributor
{
    /// <summary>Separator between the version and the label in a script file name.</summary>
    public const string VersionSeparator = "__";

    readonly Assembly assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));

    /// <inheritdoc />
    public string Name => assembly.GetName().Name ?? "Application";

    /// <inheritdoc />
    public IReadOnlyList<AtriumSqlMigration> GetMigrations()
    {
        var prefix = $".{folder}.";
        var migrations = new List<AtriumSqlMigration>();
        foreach (var resourceName in assembly.GetManifestResourceNames())
        {
            if (!resourceName.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)
                || resourceName.IndexOf(prefix, StringComparison.Ordinal) < 0)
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

            migrations.Add(new AtriumSqlMigration(
                stem[..split],
                stem[(split + VersionSeparator.Length)..].Replace('_', ' '),
                sql,
                AtriumSqlMigration.ComputeChecksum(sql)));
        }

        return migrations;
    }
}
