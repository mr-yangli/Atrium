namespace Atrium.Data;

/// <summary>Marks an entity whose rows belong to one tenant, or to the host when unassigned.</summary>
/// <remarks>
/// <para>
/// The value is server maintained. Persistence adapters fill it on insert from the ambient tenant and
/// refuse a write whose value disagrees with that tenant, so application code cannot move a row between
/// tenants by assigning this property.
/// </para>
/// <para>
/// A query filter is not a complete isolation boundary: reads, chained updates, and chained deletes are
/// constrained by it, but raw SQL and provider bulk paths are not. Keep tenant data writes on the
/// mapped entity paths.
/// </para>
/// </remarks>
public interface ITenantEntity
{
    /// <summary>Gets or sets the owning tenant identifier, or <see langword="null"/> for host-owned data.</summary>
    long? TenantId { get; set; }
}
