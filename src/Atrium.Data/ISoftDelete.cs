namespace Atrium.Data;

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
