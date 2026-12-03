namespace Atrium.MultiTenancy;

/// <summary>Ambient services available to tenant resolution contributors.</summary>
public interface ITenantResolveContext
{
    /// <summary>Gets the scope services used to obtain request specific abstractions.</summary>
    IServiceProvider Services { get; }

    /// <summary>Gets the cancellation token governing the current operation.</summary>
    CancellationToken CancellationToken { get; }
}
