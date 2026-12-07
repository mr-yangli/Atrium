using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Motte.Modularity;
using Motte.Security;

namespace Motte.MultiTenancy;

/// <summary>
/// Registers tenant registration, resolution, and the fail-closed membership default.
/// </summary>
/// <remarks>
/// Tenants, domain mappings, and the client-selection switch are read from the <c>Motte:MultiTenancy</c>
/// configuration section, so an operator registers a tenant without touching host code. A host that keeps
/// tenant rows in a database replaces <see cref="ITenantStore"/> and the bound list is simply unused.
/// </remarks>
[DependsOn(typeof(MotteMultiTenancyAbstractionsModule), typeof(MotteSecurityModule))]
public sealed class MotteMultiTenancyModule : MotteModule
{
    /// <inheritdoc />
    public override void ConfigureServices(MotteModuleContext context)
    {
        context.Bind<MotteMultiTenancyOptions>();
        context.Services.TryAddSingleton<ITenantStore, ConfigurationTenantStore>();
        context.Services.TryAddFrameworkDefault(
            ServiceDescriptor.Singleton<ITenantMemberValidator, DenyAllTenantMemberValidator>());
        context.Services.TryAddScoped<ITenantResolver, MotteTenantResolver>();
    }

    /// <inheritdoc />
    public override async ValueTask OnPreApplicationInitializationAsync(
        MotteApplicationContext context,
        CancellationToken cancellationToken)
    {
        // Tenant misconfiguration is a deployment error: surface it here instead of answering the
        // first request that happens to carry a tenant candidate. A scope is used because a
        // database-backed store is scoped, like the ORM it reads.
        var options = context.Services.GetRequiredService<IOptions<MotteMultiTenancyOptions>>().Value;
        options.Validate();
        using var scope = context.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<ITenantStore>();
        await store.GetListAsync(cancellationToken).ConfigureAwait(false);

        // Allowing a client to name a tenant without membership data would make the header the only
        // barrier between tenants, so the host must supply a validator that reads authoritative records.
        if (options.AllowClientTenantSelection
            && scope.ServiceProvider.GetRequiredService<ITenantMemberValidator>() is DenyAllTenantMemberValidator)
        {
            throw new InvalidOperationException(
                "AllowClientTenantSelection requires an ITenantMemberValidator backed by membership data; " +
                "the default validator denies every client selected tenant.");
        }
    }
}
