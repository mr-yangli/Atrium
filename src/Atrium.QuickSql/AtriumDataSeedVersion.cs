using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Security.Cryptography;
using System.Text;
using QuickSql;
using Atrium.Data;

namespace Atrium.QuickSql;

/// <summary>Record of a completed one-time data seed on the current database target.</summary>
[Table("AtriumDataSeedVersion")]
public sealed class AtriumDataSeedVersion
{
    /// <summary>Hash of the contributor name and version.</summary>
    [Key]
    [MaxLength(64)]
    public string Id { get; set; } = string.Empty;

    [MaxLength(128)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(64)]
    public string Version { get; set; } = string.Empty;

    public DateTime ExecutedAt { get; set; }
}
