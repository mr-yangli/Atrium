namespace Atrium.Data;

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
