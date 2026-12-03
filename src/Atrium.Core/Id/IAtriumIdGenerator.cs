namespace Atrium.Id;

/// <summary>Generates stable identifiers for new entities.</summary>
/// <remarks>
/// Identifiers are assigned by the application rather than the database, so a generated identity stays
/// predictable across providers and can be carried into events before the row is committed.
/// </remarks>
public interface IAtriumIdGenerator
{
    /// <summary>Returns the next identifier, strictly greater than the previous one from this generator.</summary>
    long NextId();
}
