namespace Atrium.Authorization;

/// <summary>
/// Permission-cache invalidator used when no cache is wired.
/// </summary>
/// <remarks>
/// Identity writes must be able to run without the authorization implementation assembly present, and a
/// missing cache has nothing to invalidate. This exists so that absence is a working configuration rather
/// than a composition error; the real invalidator is registered during the module configuration phase,
/// which runs before the default is offered, so a wired cache always wins. The change is still counted, so
/// a checker that remembered a decision does not keep answering from it.
/// </remarks>
public sealed class NoopPermissionCacheInvalidator : IAtriumPermissionCacheInvalidator
{
    /// <inheritdoc />
    public ValueTask InvalidateUserAsync(string userId, CancellationToken cancellationToken)
    {
        AtriumPermissionInvalidation.Invalidate();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask InvalidateTenantAsync(long? tenantId, CancellationToken cancellationToken)
    {
        AtriumPermissionInvalidation.Invalidate();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask InvalidateAllAsync(CancellationToken cancellationToken)
    {
        AtriumPermissionInvalidation.Invalidate();
        return ValueTask.CompletedTask;
    }
}
