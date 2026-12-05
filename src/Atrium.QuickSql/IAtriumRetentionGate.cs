namespace Atrium.QuickSql;

/// <summary>
/// Coordinates one periodic pass across the instances that share a database.
/// </summary>
/// <remarks>
/// <para>
/// Several replicas of one deployment all wake on the same schedule, and each would otherwise scan and
/// delete the same rows: wasted work at best, and on an InnoDB server two <c>DELETE ... WHERE Id IN</c>
/// statements over overlapping key sets can deadlock. One instance takes the lease and the others stand
/// down, which also means a persistent problem is logged once rather than once per replica.
/// </para>
/// <para>
/// A lease is a protection window, not a lock held open: an instance that dies mid-pass simply stops
/// renewing it, and the next instance takes it once it expires. A host that coordinates its jobs some other
/// way (a scheduler that already guarantees a single runner) replaces this registration and the pass simply
/// runs.
/// </para>
/// </remarks>
public interface IAtriumRetentionGate
{
    /// <summary>
    /// Takes <paramref name="name"/> for <paramref name="duration"/>, or returns <see langword="null"/> when
    /// another instance is holding it.
    /// </summary>
    /// <param name="name">What the pass guards.</param>
    /// <param name="duration">How long the protection window lasts, renewed by the holder on completion.</param>
    /// <param name="cancellationToken">Cancels before the store is touched.</param>
    /// <returns>The permit to run, or <see langword="null"/> to stand down.</returns>
    ValueTask<AtriumRetentionPermit?> TryAcquireAsync(
        string name,
        TimeSpan duration,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends a pass early so the next scheduled one on any instance may take the lease. A permit another
    /// instance has already superseded frees nothing.
    /// </summary>
    /// <param name="permit">The permit handed out by <see cref="TryAcquireAsync"/>.</param>
    /// <param name="cancellationToken">Cancels the release.</param>
    ValueTask ReleaseAsync(AtriumRetentionPermit permit, CancellationToken cancellationToken = default);
}
