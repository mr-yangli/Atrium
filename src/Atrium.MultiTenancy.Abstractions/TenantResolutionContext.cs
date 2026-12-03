using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Atrium.Modularity;

namespace Atrium.MultiTenancy;

/// <summary>Records the tenant resolution facts for the current dependency injection scope.</summary>
public sealed class TenantResolutionContext : ITenantResolutionContext
{
    /// <inheritdoc />
    public TenantResolution? Resolution { get; private set; }

    /// <summary>Stores the outcome produced by <see cref="ITenantResolver"/> for this scope.</summary>
    public void Set(TenantResolution? resolution) => Resolution = resolution;
}
