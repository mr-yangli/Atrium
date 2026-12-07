namespace Motte.Data;

/// <summary>Sink used when no audit module is registered.</summary>
public sealed class NullEntityChangeSink : IMotteEntityChangeSink
{
    /// <inheritdoc />
    public void Record(MotteEntityChangeSet changeSet)
    {
    }

    /// <inheritdoc />
    public ValueTask FlushAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
