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

/// <summary>Marks an entity whose deletion is recorded rather than executed.</summary>
/// <remarks>
/// Once a soft-delete behavior is registered, the delete path of that provider becomes an update of
/// these columns, and queries exclude the rows without repeating a filter in every repository.
/// </remarks>
public interface ISoftDelete
{
    /// <summary>Gets or sets whether the row is logically deleted.</summary>
    bool IsDeleted { get; set; }

    /// <summary>Gets or sets the UTC time of the logical deletion.</summary>
    DateTime? DeletedAt { get; set; }
}

/// <summary>Captures who created a row and when.</summary>
public interface ICreationAudited
{
    /// <summary>Gets or sets the UTC creation time, filled by the persistence adapter on insert.</summary>
    DateTime CreationTime { get; set; }

    /// <summary>Gets or sets the creating subject identifier, or <see langword="null"/> for system work.</summary>
    string? CreatorId { get; set; }
}

/// <summary>Captures the last change to a row.</summary>
public interface IModificationAudited
{
    /// <summary>Gets or sets the UTC time of the last update, stamped by the persistence adapter.</summary>
    DateTime? ModificationTime { get; set; }

    /// <summary>Gets or sets the last modifying subject identifier.</summary>
    string? ModifierId { get; set; }
}

/// <summary>Combines creation, modification, and soft-delete auditing.</summary>
public interface IFullAudited : ICreationAudited, IModificationAudited, ISoftDelete;
