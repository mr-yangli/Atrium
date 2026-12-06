using Xunit;
using QuickSql;

namespace Atrium.Core.Tests;

/// <summary>
/// Optional live database targets, so the parts of Atrium that are provider-sensitive — transactional
/// DDL, the SQL migration runner, index creation behind the retention predicates, the tracked write path —
/// are proven on more than SQLite.
/// </summary>
/// <remarks>
/// <para>
/// Resolution order matches the QuickSql test book, which is the convention this family already follows:
/// an <c>ATRIUM_&lt;PROVIDER&gt;_CONNECTION</c> environment variable, then
/// <c>atrium-test.&lt;provider&gt;.connection.local.txt</c> at this repository's root, then the sibling
/// <c>../sql/quicksql-test.&lt;provider&gt;.connection.local.txt</c>. The last one is deliberate: the
/// credentials already live there, and copying them into a second repository doubles the number of places a
/// secret has to be rotated.
/// </para>
/// <para>
/// Missing or unreachable targets skip the test rather than pass vacuously, which is the same rule the live
/// Redis tests follow (see <c>RedisTarget</c> and <c>docs/testing.md</c>).
/// </para>
/// </remarks>
static class LiveDbTargets
{
    /// <summary>The schema Atrium's live tests own. Created on demand so the shared databases stay untouched.</summary>
    internal const string DatabaseName = "atrium_it";

    internal static readonly (DbKind Kind, string Provider, string EnvVariable)[] All =
    [
        (DbKind.PostgreSql, "postgres", "ATRIUM_POSTGRES_CONNECTION"),
        (DbKind.MySql, "mysql", "ATRIUM_MYSQL_CONNECTION"),
        (DbKind.Xugu, "xugu", "ATRIUM_XUGU_CONNECTION"),
        (DbKind.OceanBase, "oceanbase", "ATRIUM_OCEANBASE_CONNECTION"),
    ];

    /// <summary>
    /// A connection string pointing at <see cref="DatabaseName"/>, or <see langword="null"/> when the target
    /// is not configured on this machine.
    /// </summary>
    internal static string? Connection(DbKind kind)
    {
        var entry = Array.Find(All, candidate => candidate.Kind == kind);
        if (entry.Provider is null)
        {
            return null;
        }

        var fromEnv = Environment.GetEnvironmentVariable(entry.EnvVariable);
        var raw = !string.IsNullOrWhiteSpace(fromEnv)
            ? fromEnv.Trim()
            : ReadFile($"atrium-test.{entry.Provider}.connection.local.txt")
                ?? ReadFile($"quicksql-test.{entry.Provider}.connection.local.txt");
        return raw is null ? null : WithDatabase(raw, DatabaseName);
    }

    /// <summary>Skips unless a connection is configured, Atrium’s own database exists, and the server answers.</summary>
    internal static async Task SkipUnlessAvailableAsync(DbKind kind)
    {
        var connection = Connection(kind);
        if (connection is null)
        {
            Assert.Skip($"未配置 {kind} 活靶（环境变量或 *.connection.local.txt 都没有）。");
        }

        // Create first: probing a database that the run has not created yet would report an unreachable
        // server for what is only a missing schema of ours.
        await EnsureDatabaseAsync(kind);

        try
        {
            var orm = QuickSqlOrm.Create(kind, connection!);
            await orm.Ado.ExecuteScalarAsync("SELECT 1");
        }
        catch (Exception exception)
        {
            Assert.Skip($"{kind} 活靶连不上：{exception.Message.Split('\n')[0]}");
        }
    }

    /// <summary>
    /// Ensures Atrium's own database exists on the target, so live tests never write into a shared schema.
    /// A server that refuses the creation is reported as unavailable instead of failing the run.
    /// </summary>
    internal static async Task EnsureDatabaseAsync(DbKind kind)
    {
        var connection = Connection(kind);
        if (connection is null)
        {
            return;
        }

        var admin = SwapDatabase(connection, kind switch
        {
            DbKind.MySql or DbKind.OceanBase => "mysql",
            DbKind.PostgreSql => "postgres",
            _ => "SYSTEM",
        });

        try
        {
            var orm = QuickSqlOrm.Create(kind, admin);
            await orm.Ado.ExecuteNonQueryAsync($"CREATE DATABASE {DatabaseName}");
        }
        catch (Exception exception) when (
            // Already present is the normal path after the first run, and a role without CREATEDB privileges
            // still lets the tests run against an existing database.
            exception.Message.Contains("exist", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("permission", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("denied", StringComparison.OrdinalIgnoreCase))
        {
        }
        catch (Exception exception)
        {
            // A server that is down or refuses the driver is unavailable, not a framework failure: the probe
            // in SkipUnlessAvailableAsync turns this into a skip that carries the server's own first line.
            System.Diagnostics.Debug.WriteLine(exception.Message);
        }
    }

    static string? ReadFile(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            // The Atrium root first, then the QuickSql repository beside it: one copy of the credentials.
            foreach (var root in new[] { dir.FullName, Path.Combine(dir.FullName, "sql") })
            {
                var path = Path.Combine(root, name);
                if (!File.Exists(path))
                {
                    continue;
                }

                var line = File.ReadLines(path).FirstOrDefault(candidate =>
                    !candidate.StartsWith('#') && !string.IsNullOrWhiteSpace(candidate));
                if (line is not null)
                {
                    return line.Trim();
                }
            }

            if (dir.Parent is null)
            {
                break;
            }
        }

        return null;
    }

    static string WithDatabase(string connection, string database)
        => SwapDatabase(connection, database);

    static string SwapDatabase(string connection, string database)
    {
        var parts = connection.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        List<string> kept = [];
        var replaced = false;
        foreach (var part in parts)
        {
            var key = part.Split('=', 2)[0].Trim();
            if (key.Equals("Database", StringComparison.OrdinalIgnoreCase)
                || key.Equals("Initial Catalog", StringComparison.OrdinalIgnoreCase)
                || key.Equals("dbname", StringComparison.OrdinalIgnoreCase)
                || key.Equals("service_name", StringComparison.OrdinalIgnoreCase))
            {
                kept.Add($"Database={database}");
                replaced = true;
                continue;
            }

            kept.Add(part);
        }

        return replaced
            ? string.Join(';', kept)
            : string.Concat(string.Join(';', kept), ";Database=", database);
    }
}
