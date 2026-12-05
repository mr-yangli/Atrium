using System.Collections.Concurrent;

namespace Atrium.Caching;

/// <summary>
/// Coalesces concurrent producers for the same cache key inside one process.
/// </summary>
/// <remarks>
/// <para>
/// Providers use this so a cold key triggers one factory run per process rather than one per caller. It is
/// deliberately process local: a cross-instance request shed would need a shared lock and a policy for the
/// holder failing while it computes, which no provider here promises.
/// </para>
/// <para>
/// A failed factory is not cached and every waiter observes the same failure, so a store outage surfaces
/// instead of being remembered as an empty answer.
/// </para>
/// </remarks>
public sealed class AtriumCacheSingleFlight
{
    // The type is part of the token because one key shape may hold different CLR values.
    readonly ConcurrentDictionary<string, Task> _producers = new(StringComparer.Ordinal);

    /// <summary>
    /// Runs <paramref name="factory"/> unless another caller already started it for this key and type, in
    /// which case the existing result is awaited.
    /// </summary>
    public async ValueTask<T> RunAsync<T>(
        string token,
        Func<CancellationToken, ValueTask<T>> factory,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ArgumentNullException.ThrowIfNull(factory);

        if (_producers.TryGetValue(token, out var existing))
        {
            return await ((Task<T>)existing).WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        var producer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = _producers.GetOrAdd(token, producer.Task);
        if (!ReferenceEquals(current, producer.Task))
        {
            return await ((Task<T>)current).WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var value = await factory(cancellationToken).ConfigureAwait(false);
            producer.SetResult(value);
            return value;
        }
        catch (Exception exception)
        {
            producer.SetException(exception);
            throw;
        }
        finally
        {
            _producers.TryRemove(new KeyValuePair<string, Task>(token, producer.Task));
        }
    }
}
