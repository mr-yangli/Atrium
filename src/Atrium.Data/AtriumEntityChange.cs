namespace Atrium.Data;

/// <summary>One column-level change observed while a tracked entity was saved.</summary>
/// <param name="PropertyName">Mapped member name.</param>
/// <param name="OldValue">Value the store held, or <see langword="null"/> for a new row.</param>
/// <param name="NewValue">Value being written.</param>
public readonly record struct AtriumEntityChange(
    string PropertyName,
    object? OldValue,
    object? NewValue);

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

/// <summary>
/// Receives entity change sets produced by a persistence adapter.
/// </summary>
/// <remarks>
/// The sink is deliberately synchronous and buffered by its implementation: an adapter calls it while the
/// save is being prepared, and anything the sink persists must join the same transaction so a rollback
/// cannot leave an audit row describing a change that never landed.
/// </remarks>
public interface IAtriumEntityChangeSink
{
    /// <summary>Records one entity's changes for the current save.</summary>
    void Record(AtriumEntityChangeSet changeSet);

    /// <summary>
    /// Called after a save completed, so a sink with no enclosing transaction can persist what it buffered.
    /// A sink that writes as a unit of work participant treats this as a no-op.
    /// </summary>
    ValueTask FlushAsync(CancellationToken cancellationToken);
}

/// <summary>Sink used when no audit module is registered.</summary>
public sealed class NullEntityChangeSink : IAtriumEntityChangeSink
{
    /// <inheritdoc />
    public void Record(AtriumEntityChangeSet changeSet)
    {
    }

    /// <inheritdoc />
    public ValueTask FlushAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
