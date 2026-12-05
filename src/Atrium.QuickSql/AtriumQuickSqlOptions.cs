using QuickSql;
using QuickSql.Schema;

namespace Atrium.QuickSql;

/// <summary>How Atrium configures a QuickSql assembly root.</summary>
/// <remarks>
/// Read from the <c>Atrium:QuickSql</c> section. Setting <see cref="DbKind"/> together with a connection
/// string there is enough to register the ORM: the host writes no registration line at all.
/// </remarks>
public sealed class AtriumQuickSqlOptions
{
    /// <summary>Configuration section this type is bound from.</summary>
    public const string SectionName = "Atrium:QuickSql";

    /// <summary>
    /// Gets or sets the database kind. When set, <see cref="AtriumQuickSqlModule"/> registers the ORM itself
    /// from this section; leave it null and call <c>AddAtriumQuickSqlOrm</c> for a connection string that
    /// only code can produce, such as one resolved through a secret client.
    /// </summary>
    public DbKind? DbKind { get; set; }

    /// <summary>
    /// Gets or sets the connection string of the shared (host) database. Ignored when
    /// <see cref="ConnectionStringName"/> names an entry under <c>ConnectionStrings</c>, which is the place
    /// for it in a deployed environment; a literal value belongs in development settings only.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>Gets or sets the <c>ConnectionStrings</c> key to read the connection string from.</summary>
    public string? ConnectionStringName { get; set; }

    /// <summary>
    /// Gets or sets the structure synchronization policy. Null keeps QuickSql's own default, which does no
    /// automatic schema change on the request startup path; schema work belongs to the DbMigrator.
    /// </summary>
    public SchemaSyncPolicy? SchemaSync { get; set; }

    /// <summary>Gets or sets whether structure sync runs outside the Development environment as well.</summary>
    public bool ForceSchemaSync { get; set; }

    /// <summary>Gets or sets the command timeout in seconds. Null keeps QuickSql's default.</summary>
    public int? CommandTimeoutSeconds { get; set; }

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
    /// Snowflake worker identifier used for entity keys. Every active process needs its own, because two
    /// generators sharing one identifier can mint the same key.
    /// </summary>
    /// <remarks>
    /// Left null, the value is derived from the machine name and process identifier rather than defaulting
    /// to a constant: a shared default is the one configuration mistake that produces duplicate primary keys
    /// only after two nodes are already writing. Production deployments should still pin it explicitly so a
    /// restarted process keeps the identity its earlier rows were written under.
    /// </remarks>
    public int? WorkerId { get; set; }

    /// <summary>The identifier actually used, deriving one when the host did not pin it.</summary>
    public int ResolveWorkerId() => WorkerId ?? Derive();

    static int Derive()
    {
        // FNV-1a over machine + pid: stable for a given process, and different across processes on one box
        // and across boxes with equal process ids.
        var text = $"{Environment.MachineName}|{Environment.ProcessId}";
        var hash = 2166136261u;
        foreach (var character in text)
        {
            hash = (hash ^ character) * 16777619u;
        }

        return (int)(hash % 1024);
    }

    internal void Validate()
    {
        if (WorkerId is < 0 or > 1023)
        {
            throw new ArgumentOutOfRangeException(nameof(WorkerId), WorkerId, "The Snowflake worker identifier must be 0..1023.");
        }

        if (CommandTimeoutSeconds is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(CommandTimeoutSeconds),
                CommandTimeoutSeconds,
                "The command timeout must be positive when it is set.");
        }
    }
}
