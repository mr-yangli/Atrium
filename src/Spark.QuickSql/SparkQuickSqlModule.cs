using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Spark.Data;
using Spark.Modularity;
using Spark.MultiTenancy;
using Spark.Security;
using Spark.Uow;

namespace Spark.QuickSql;

/// <summary>
/// Wires QuickSql as the framework persistence adapter: tenant routing, query filters, soft delete,
/// and audited writes.
/// </summary>
/// <remarks>
/// The host still chooses the database and calls <see cref="SparkQuickSqlServiceCollectionExtensions"/>;
/// this module supplies the contracts the conventions resolve from the request or job scope.
/// </remarks>
[DependsOn(
    typeof(SparkDataModule),
    typeof(SparkMultiTenancyAbstractionsModule),
    typeof(SparkSecurityModule),
    typeof(SparkUowModule))]
public sealed class SparkQuickSqlModule : SparkModule
{
    /// <inheritdoc />
    public override void ConfigureServices(SparkModuleContext context)
    {
        context.Services.AddOptions<SparkQuickSqlOptions>();
        // Logging is resolved optionally: a host without a pipeline still learns about post-commit
        // failures because the unit of work rethrows them to the caller.
        context.Services.TryAddScoped<ISparkUnitOfWorkManager>(static provider => new SparkQuickSqlUnitOfWorkManager(
            provider.GetRequiredService<global::QuickSql.QuickSqlOrm>(),
            provider.GetService<Microsoft.Extensions.Logging.ILogger<SparkQuickSqlUnitOfWork>>()));

        // Scoped so the audit entry names the request or job that opened the boundary.
        context.Services.TryAddScoped<ISparkCrossTenantScope, SparkCrossTenantScope>();
        context.Services.TryAddSingleton<ITenantConnectionStringResolver>(static services =>
            new ConfigurationTenantConnectionStringResolver(
                services.GetRequiredService<IOptions<SparkQuickSqlOptions>>(),
                services.GetService<IConfiguration>()));
    }

    /// <inheritdoc />
    public override ValueTask OnPreApplicationInitializationAsync(
        SparkApplicationContext context,
        CancellationToken cancellationToken)
    {
        // Being in the graph without an ORM to configure is a silent no-op, so it is checked before the
        // host takes traffic. It happens here rather than during composition because the host usually
        // calls AddSparkQuickSqlOrm after AddSparkApplication.
        using var scope = context.Services.CreateScope();
        if (scope.ServiceProvider.GetService<global::QuickSql.QuickSqlOrm>() is null)
        {
            throw new InvalidOperationException(
                "SparkQuickSqlModule is in the module graph but no QuickSqlOrm is registered. " +
                "Call AddSparkQuickSqlOrm on the host service collection.");
        }

        return ValueTask.CompletedTask;
    }
}
