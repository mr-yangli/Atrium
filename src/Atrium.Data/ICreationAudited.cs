namespace Atrium.Data;

/// <summary>Captures who created a row and when.</summary>
public interface ICreationAudited
{
    /// <summary>Gets or sets the UTC creation time, filled by the persistence adapter on insert.</summary>
    DateTime CreationTime { get; set; }

    /// <summary>Gets or sets the creating subject identifier, or <see langword="null"/> for system work.</summary>
    string? CreatorId { get; set; }
}
