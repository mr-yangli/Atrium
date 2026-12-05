using System.Security.Cryptography;
using System.Text;

namespace Atrium.QuickSql;

/// <summary>
/// One versioned SQL script, with the checksum that proves what was applied is what is in the repository.
/// </summary>
/// <param name="Version">Sort key, unique within its contributor: <c>0001</c>, <c>2026_04_18</c>, <c>3</c>.</param>
/// <param name="Name">Short human label, recorded for whoever reads the migration table.</param>
/// <param name="Sql">The script, exactly as it will be sent.</param>
/// <param name="Checksum">SHA-256 of the normalized script text.</param>
/// <remarks>
/// A versioned script is immutable by contract: the version row remembers the checksum, and a later edit to
/// a script that has already run anywhere is a deployment fault rather than a migration. The runner refuses
/// it instead of running a statement nobody reviewed or silently skipping one somebody changed.
/// </remarks>
public sealed record AtriumSqlMigration(
    string Version,
    string Name,
    string Sql,
    string Checksum)
{
    /// <summary>
    /// Hashes a script over normalized text so a checkout on a different operating system does not read as a
    /// change of the migration.
    /// </summary>
    /// <param name="sql">The script text.</param>
    public static string ComputeChecksum(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var normalized = sql.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();
    }
}
