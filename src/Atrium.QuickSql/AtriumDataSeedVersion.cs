using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Atrium.Data;

namespace Atrium.QuickSql;

/// <summary>Record of a completed one-time data seed on the current database target.</summary>
[Table("AtriumDataSeedVersion")]
public sealed class AtriumDataSeedVersion : Atrium.Data.IEntity<string>
{
    /// <summary>Hash of the contributor name and version.</summary>
    [Key]
    [MaxLength(64)]
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Tenant the seed ran for, or null for the host scope. Versioned records are per tenant because a
    /// shared database needs each new tenant to receive the migrations that ran before it existed; a single
    /// global record would report the work as already done.
    /// </summary>
    public long? TenantId { get; set; }

    /// <summary>Contributor name as declared.</summary>
    [MaxLength(128)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Version label that ran once per target.</summary>
    [MaxLength(64)]
    public string Version { get; set; } = string.Empty;

    /// <summary>UTC instant the contributor completed successfully.</summary>
    public DateTime ExecutedAt { get; set; }
}
