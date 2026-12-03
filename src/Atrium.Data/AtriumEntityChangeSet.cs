namespace Atrium.Data;

/// <summary>Changes recorded for one entity in one save.</summary>
/// <param name="EntityType">Clr type the persistence layer mapped.</param>
/// <param name="EntityTypeName">Readable type name for stored audit rows.</param>
/// <param name="EntityKey">Primary key rendered for display, when known.</param>
/// <param name="Operation">One of <c>inserted</c>, <c>updated</c>, <c>deleted</c>.</param>
/// <param name="Changes">Column changes; empty when the writer only recorded an operation.</param>
public readonly record struct AtriumEntityChangeSet(
    Type EntityType,
    string EntityTypeName,
    string? EntityKey,
    string Operation,
    IReadOnlyList<AtriumEntityChange> Changes);
