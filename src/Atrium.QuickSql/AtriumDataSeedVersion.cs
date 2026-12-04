using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Atrium.QuickSql;

/// <summary>Record of a completed one-time data seed on the current database target.</summary>
[Table("AtriumDataSeedVersion")]
public sealed class AtriumDataSeedVersion
{
    /// <summary>Hash of the contributor name and version.</summary>
    [Key]
    [MaxLength(64)]
    public string Id { get; set; } = string.Empty;

    /// <summary>Contributor name as declared.</summary>
    [MaxLength(128)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Version label that ran once per target.</summary>
    [MaxLength(64)]
    public string Version { get; set; } = string.Empty;

    /// <summary>UTC instant the contributor completed successfully.</summary>
    public DateTime ExecutedAt { get; set; }
}
