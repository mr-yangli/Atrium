namespace Atrium.Authorization;

/// <summary>Stand-in grant store used before identity persistence is wired, which grants nothing.</summary>
public sealed class EmptyPermissionGrantStore : IPermissionGrantStore
{
    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PermissionGrantRecord>> FindAsync(
        PermissionGrantQuery query,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IReadOnlyList<PermissionGrantRecord>>([]);
    }
}
