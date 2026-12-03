using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Atrium.QuickSql;

/// <summary>How Atrium configures a QuickSql assembly root.</summary>
public sealed class AtriumQuickSqlOptions
{
    /// <summary>
    /// Gets or sets whether every query, chained update, and chained delete on <see cref="Data.ITenantEntity"/>
    /// is constrained to the ambient tenant. Registered as mandatory, so it cannot be switched off with
    /// <c>IgnoreQueryFilters()</c>.
    /// </summary>
    public bool ApplyTenantFilters { get; set; } = true;

    /// <summary>Gets or sets whether <see cref="Data.ISoftDelete"/> deletes become logical updates.</summary>
    public bool ApplySoftDelete { get; set; } = true;

    /// <summary>Gets or sets whether creation and modification audit columns are filled by the framework.</summary>
    public bool ApplyAuditFields { get; set; } = true;

    /// <summary>
    /// Gets or sets whether tracked writes hand a change set to the registered <see cref="Data.IAtriumEntityChangeSink"/>.
    /// The sink decides what is stored and how it is redacted; with no audit module registered this costs one lookup.
    /// </summary>
    public bool AuditEntityChanges { get; set; } = true;

    /// <summary>
    /// Gets or sets whether a write whose tenant disagrees with the ambient tenant is refused.
    /// Turning this off lets code move rows between tenants and belongs in reviewed migration paths only.
    /// </summary>
    public bool RejectForeignTenantWrites { get; set; } = true;

    /// <summary>
    /// Tenant connection strings keyed by <see cref="MultiTenancy.TenantInfo.ConnectionStringName"/>, used
    /// when the host does not keep them in the standard <c>ConnectionStrings</c> configuration section.
    /// </summary>
    public Dictionary<string, string> TenantConnectionStrings { get; } = [];

    /// <summary>
    /// Gets or sets the Snowflake worker identifier used for entity keys. Every active process needs its own,
    /// because two generators sharing a worker identifier can produce the same key.
    /// </summary>
    public int WorkerId { get; set; } = 1;

    internal void Validate()
    {
        if (WorkerId is < 0 or > 1023)
        {
            throw new ArgumentOutOfRangeException(nameof(WorkerId), WorkerId, "The Snowflake worker identifier must be 0..1023.");
        }
    }
}
