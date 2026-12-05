namespace Atrium.QuickSql;

/// <summary>
/// A SQL migration history that cannot be applied as written: a script changed after it ran, or a version is
/// declared or recorded twice.
/// </summary>
/// <remarks>
/// Thrown as its own type because the answer is never "try again": the history itself has to be repaired. The
/// migration entry rethrows it unwrapped so the message that names the contributor, the version, and both
/// checksums is what an operator reads, rather than that text buried in an inner exception.
/// </remarks>
public sealed class AtriumSqlMigrationException(string message)
    : InvalidOperationException(message);
