using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Spark.Modularity;
using Spark.Security;

namespace Spark.MultiTenancy;

/// <summary>
/// Registers tenant registration, resolution, and the fail-closed membership default.
/// </summary>
[DependsOn(typeof(SparkMultiTenancyAbstractionsModule), typeof(SparkSecurityModule))]
public sealed class SparkMultiTenancyModule : SparkModule
{
    /// <inheritdoc />
    public override void ConfigureServices(SparkModuleContext context)
    {
        context.Services.AddOptions<SparkMultiTenancyOptions>();
        context.Services.TryAddSingleton<ITenantStore, ConfigurationTenantStore>();
        context.Services.TryAddSingleton<ITenantMemberValidator, DenyAllTenantMemberValidator>();
        context.Services.TryAddScoped<ITenantResolver, SparkTenantResolver>();
    }

    /// <inheritdoc />
    public override async ValueTask OnPreApplicationInitializationAsync(
        SparkApplicationContext context,
        CancellationToken cancellationToken)
    {
        // Tenant misconfiguration is a deployment error: surface it here instead of answering the
        // first request that happens to carry a tenant candidate. A scope is used because a
        // database-backed store is scoped, like the ORM it reads.
        var options = context.Services.GetRequiredService<IOptions<SparkMultiTenancyOptions>>().Value;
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
