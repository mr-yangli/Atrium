namespace Atrium.Data;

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
