using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using QuickSql.Metadata;
using Atrium.Data;

namespace Atrium.QuickSql;

/// <summary>
/// Proof that one versioned SQL script ran on this database, and which text ran.
/// </summary>
/// <remarks>
/// The row lives in the database it describes, which is what makes a per-tenant deployment answerable: a
/// tenant on its own server has its own history, and a missing row there is a real gap rather than something
/// the host database's success hides.
/// </remarks>
[Table("AtriumSqlMigration")]
[Index(nameof(Contributor), nameof(AppliedAt))]
public sealed class AtriumSqlMigrationRun : Atrium.Data.IEntity<string>
{
    /// <summary>Stable hash of contributor and version, so two modules may each have a version 0007.</summary>
    // Declared twice on purpose: [MaxLength] carries the validation meaning, and [QuickColumn(Length)] is the
    // layer the primary-key DDL path reads. With the annotation alone MySQL received
    // "Id TEXT NOT NULL … PRIMARY KEY (Id)", which the server rejects because a TEXT key needs a length.
    [Key]
    [MaxLength(64)]
    [QuickColumn(IsIdentity = TriState.No, Length = 64)]
    public string Id { get; set; } = string.Empty;

    /// <summary>The module that shipped the script.</summary>
    [MaxLength(128)]
    public string Contributor { get; set; } = string.Empty;

    /// <summary>Script version within that contributor's history.</summary>
    [MaxLength(64)]
    public string Version { get; set; } = string.Empty;

    /// <summary>Short label, for whoever reads this table after an incident.</summary>
    [MaxLength(256)]
    public string Name { get; set; } = string.Empty;

    /// <summary>SHA-256 of the script that ran. A later change to the same version is detected, not applied.</summary>
    [MaxLength(64)]
    public string Checksum { get; set; } = string.Empty;

    /// <summary>UTC instant the script was applied.</summary>
    public DateTime AppliedAt { get; set; }

    /// <summary>Wall-clock duration of the script, which is what tells an operator a migration is the slow part.</summary>
    public int DurationMilliseconds { get; set; }

    /// <summary>Host that applied it, for the case where two machines disagree about what ran.</summary>
    [MaxLength(128)]
    public string? MachineName { get; set; }
}
