namespace Atrium.Data;

/// <summary>Captures the last change to a row.</summary>
public interface IModificationAudited
{
    /// <summary>Gets or sets the UTC time of the last update, stamped by the persistence adapter.</summary>
    DateTime? ModificationTime { get; set; }

    /// <summary>Gets or sets the last modifying subject identifier.</summary>
    string? ModifierId { get; set; }
}
