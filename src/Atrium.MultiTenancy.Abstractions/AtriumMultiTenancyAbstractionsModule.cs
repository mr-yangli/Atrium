using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Atrium.Modularity;

namespace Atrium.MultiTenancy;

/// <summary>
/// Registers the provider-neutral tenant context. The default scope is the host, so a request that
/// never resolves a tenant cannot accidentally read another tenant's rows.
/// </summary>
public sealed class AtriumMultiTenancyAbstractionsModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        context.Services.TryAddSingleton<ICurrentTenant, CurrentTenant>();
        context.Services.TryAddScoped<TenantResolutionContext>();
        context.Services.TryAddScoped<ITenantResolutionContext>(
            static services => services.GetRequiredService<TenantResolutionContext>());
    }

    /// <inheritdoc />
    public override void PostConfigureServices(AtriumModuleContext context)
    {
        // Failing here keeps a mis-composed host from serving traffic that silently reads the wrong scope.
        var hasStore = HasDescriptor(context.Services, typeof(ITenantStore));
        var hasResolver = HasDescriptor(context.Services, typeof(ITenantResolver));
        if (hasStore != hasResolver)
        {
            throw new InvalidOperationException(hasStore
                ? "An ITenantStore is registered but no ITenantResolver is available. " +
                  "Register AtriumMultiTenancyModule so tenant candidates are resolved and validated."
                : "An ITenantResolver is registered without an ITenantStore, so no candidate can be validated. " +
                  "Register a tenant store or remove the resolver.");
        }
    }

    static bool HasDescriptor(IServiceCollection services, Type serviceType)
    {
        for (var index = services.Count - 1; index >= 0; index--)
        {
            if (services[index].ServiceType == serviceType)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Records the tenant resolution facts for the current dependency injection scope.</summary>
public sealed class TenantResolutionContext : ITenantResolutionContext
{
    /// <inheritdoc />
    public TenantResolution? Resolution { get; private set; }

    /// <summary>Stores the outcome produced by <see cref="ITenantResolver"/> for this scope.</summary>
    public void Set(TenantResolution? resolution) => Resolution = resolution;
}
