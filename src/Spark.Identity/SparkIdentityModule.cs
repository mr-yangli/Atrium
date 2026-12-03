using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using QuickId;
using Spark.Authorization;
using Spark.Data;
using Spark.Id;
using Spark.Modularity;
using Spark.MultiTenancy;
using Spark.QuickSql;
using Spark.Security;

namespace Spark.Identity;

/// <summary>
/// Registers framework-owned accounts, roles, permission grants, and refresh tokens on QuickSql.
/// </summary>
[DependsOn(
    typeof(SparkSecurityModule),
    typeof(SparkDataModule),
    typeof(SparkMultiTenancyAbstractionsModule),
    typeof(SparkAuthorizationAbstractionsModule),
    typeof(SparkQuickSqlModule))]
public sealed class SparkIdentityModule : SparkModule
{
    /// <inheritdoc />
    public override void ConfigureServices(SparkModuleContext context)
    {
        var services = context.Services;
        services.AddOptions<SparkIdentityOptions>()
            .Validate(
                static options =>
                {
                    try
                    {
                        options.Validate();
                        return true;
                    }
                    catch (ArgumentException)
                    {
                        return false;
                    }
                },
                "SparkIdentityOptions has an out-of-range password, lockout, worker, or refresh token setting.")
            .ValidateOnStart();

        services.TryAddSingleton<ISparkIdGenerator>(static provider => new QuickIdGenerator(
            provider.GetRequiredService<IOptions<SparkIdentityOptions>>().Value.WorkerId));
        services.TryAddSingleton<ISparkPasswordHasher, SparkPasswordHasher>();
        services.TryAddSingleton<ISparkPasswordPolicy, SparkPasswordPolicy>();
        services.TryAddScoped<SparkIdentityDbContext>();
        services.TryAddScoped<ISparkUserManager, SparkUserManager>();
        services.TryAddScoped<ISparkRoleManager, SparkRoleManager>();
        services.TryAddScoped<ISparkPermissionGrantManager, SparkPermissionGrantManager>();
        services.TryAddScoped<ISparkRefreshTokenService, SparkRefreshTokenService>();
        // Module order decides who registers first, and the tenancy module's fail-closed default would
        // otherwise keep winning: replace so account data is what membership checks read.
        services.Replace(ServiceDescriptor.Scoped<ITenantMemberValidator, SparkTenantMemberValidator>());
        services.AddSingleton<IQuickSqlSchemaContributor, SparkIdentitySchemaContributor>();

        // Identity supplies the grant rows that the authorization providers read; the framework default
        // grants nothing, so replacing it is the point of registering this module.
        services.Replace(ServiceDescriptor.Scoped<IPermissionGrantStore, SparkPermissionGrantStore>());
    }
}

/// <summary>Snowflake identifiers configured with the deployment's worker identifier.</summary>
public sealed class QuickIdGenerator : ISparkIdGenerator
{
    readonly SnowflakeIdGenerator _generator;

    /// <summary>Creates a generator for one worker identifier, unique across active processes.</summary>
    public QuickIdGenerator(int workerId) => _generator = new SnowflakeIdGenerator(workerId);

    /// <inheritdoc />
    public long NextId() => _generator.NextId();
}

/// <summary>Contributes the identity tables so structure sync sees them.</summary>
public sealed class SparkIdentitySchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(global::QuickSql.QuickSqlOrm orm)
    {
        orm.Schemas.Contract<SparkUser>();
        orm.Schemas.Contract<SparkRole>();
        orm.Schemas.Contract<SparkUserRole>();
        orm.Schemas.Contract<SparkPermissionGrantRow>();
        orm.Schemas.Contract<SparkRefreshToken>();
    }
}
