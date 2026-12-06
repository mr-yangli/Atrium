using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;
using QuickSql.Metadata;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Keeps generated schema identifiers inside the limits the supported servers enforce. These are the
/// failures that otherwise surface on a customer's MySQL box after the offline suite went green.
/// </summary>
public sealed class AtriumSchemaNamingTests
{
    /// <summary>MySQL allows 64 characters for an index name; PostgreSQL folds to 63 for any identifier.</summary>
    private const int MaxIndexName = 63;

    [Theory]
    [MemberData(nameof(EntityIndexes))]
    public void GeneratedIndexNamesFitEverySupportedServer(string tableName, string indexName)
    {
        Assert.True(
            indexName.Length <= MaxIndexName,
            $"'{tableName}' declares an index whose generated name '{indexName}' is {indexName.Length} characters"
            + $"; the limit is {MaxIndexName}. Shorten the table name, narrow the index, or declare it through"
            + " the fluent layer with an explicit name. MySQL refuses the longer name outright, and PostgreSQL"
            + " truncates it, which silently renames the index in the catalog.");
    }

    [Fact]
    public void NoTwoEntitiesShareATableName()
    {
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (table, type) in EntityTables())
        {
            Assert.True(
                seen.TryAdd(table, type),
                $"'{type}' and '{seen[table]}' both map to table '{table}', so structure sync would build one"
                + " table from two contracts and whichever resolves last wins.");
        }
    }

    public static TheoryData<string, string> EntityIndexes()
    {
        var data = new TheoryData<string, string>();
        foreach (var type in EntityTypes())
        {
            var table = TableName(type);
            foreach (var index in type.GetCustomAttributes<IndexAttribute>())
            {
                // Mirrors QuickSql's derivation (EntityContractFactory: "IX_" + entity + members) so a future
                // long composite fails here instead of on a live server.
                data.Add(table, "IX_" + table + "_" + string.Join("_", index.MemberNames));
            }
        }

        return data;
    }

    static IEnumerable<(string Table, string Type)> EntityTables()
    {
        foreach (var type in EntityTypes())
        {
            yield return (TableName(type), type.FullName ?? type.Name);
        }
    }

    static string TableName(Type type) => type.GetCustomAttribute<TableAttribute>()?.Name ?? type.Name;

    static IReadOnlyList<Type> EntityTypes()
    {
        // Every Atrium assembly in the output rather than only the ones this book references: an index that
        // overflows can live in any package, and the guard is worth nothing if it can be missed.
        List<Type> candidates = [];
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "Atrium.*.dll"))
        {
            Assembly assembly;
            try
            {
                assembly = Assembly.LoadFrom(file);
            }
            catch (Exception exception) when (exception is BadImageFormatException)
            {
                continue;
            }

            foreach (var type in SafeTypes(assembly))
            {
                if (type.GetCustomAttribute<TableAttribute>() is not null
                    && type.GetCustomAttributes<IndexAttribute>().Any())
                {
                    candidates.Add(type);
                }
            }
        }

        Assert.True(
            candidates.Count >= 10,
            $"only {candidates.Count} indexed entities were found; the assembly scan is not seeing the packages");
        return candidates;
    }

    static IEnumerable<Type> SafeTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.Where(static type => type is not null).ToList()!;
        }
    }
}
