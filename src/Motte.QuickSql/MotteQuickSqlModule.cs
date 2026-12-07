using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuickSql;
using QuickSql.Schema;
using Motte.Data;
using Motte.Modularity;
using Motte.MultiTenancy;
using Motte.Security;
using Motte.Uow;

namespace Motte.QuickSql;

/// <summary>
/// Wires QuickSql as the framework persistence adapter: tenant routing, query filters, soft delete,
/// and audited writes.
/// </summary>
/// <remarks>
/// <para>
/// Two ways to get an ORM, and configuration is the shorter one. A <c>DbKind</c> and a connection string
/// under <c>Motte:QuickSql</c> make this module register it, so the host writes no data-access line at all;
/// a host whose connection string only code can produce calls
/// <see cref="MotteQuickSqlServiceCollectionExtensions.AddMotteQuickSqlOrm(IServiceCollection, DbKind, string, Action{QuickSqlOrmBuilder}?)"/>
/// instead, and a call made there overrides what configuration asked for. Either way this module supplies
/// the contracts the conventions resolve from the request or job scope.
/// </para>
/// <para>
/// The conventions themselves (tenant filters, soft delete, audit stamping, the write guard) are toggles on
/// <see cref="MotteQuickSqlOptions"/> and therefore configuration, not code.
/// </para>
/// </remarks>
[DependsOn(
    typeof(MotteDataModule),
    typeof(MotteMultiTenancyAbstractionsModule),
    typeof(MotteSecurityModule),
    typeof(MotteUowModule))]
public sealed class MotteQuickSqlModule : MotteModule
{
    /// <inheritdoc />
    public override void ConfigureServices(MotteModuleContext context)
    {
        context.Bind<MotteQuickSqlOptions>()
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
                "MotteQuickSqlOptions requires a WorkerId between 0 and 1023 and a positive CommandTimeoutSeconds when set.")
            .ValidateOnStart();

        // One identifier generator per process, shared by every module that assigns entity keys.
        context.Services.TryAddSingleton<global::Motte.Id.IMotteIdGenerator>(static provider =>
        {
            var settings = provider.GetRequiredService<IOptions<MotteQuickSqlOptions>>().Value;
            var workerId = settings.ResolveWorkerId();
            if (settings.WorkerId is null)
            {
                // The derived value is written once at startup: a duplicate-key incident is far easier to
                // read in the log than to reconstruct afterwards from process ids.
                provider.GetService<ILogger<MotteQuickSqlModule>>()
                    ?.LogInformation("Motte Snowflake worker identifier derived as {WorkerId}; pin MotteQuickSqlOptions.WorkerId for a stable identity across restarts.", workerId);
            }

            return new QuickIdGenerator(workerId);
        });
        // Logging is resolved optionally: a host without a pipeline still learns about post-commit
        // failures because the unit of work rethrows them to the caller.
        context.Services.TryAddScoped<IMotteUnitOfWorkManager>(static provider => new MotteQuickSqlUnitOfWorkManager(
            provider.GetRequiredService<QuickSqlOrm>(),
            provider.GetService<ILogger<MotteQuickSqlUnitOfWork>>()));

        // Retention: every module that owns expiring data contributes a participant by convention, so the
        // schedule is the only thing left to configure. The pass itself is a public runner, for a host that
        // turns the schedule off and drives it from a scheduler it already has.
        context.Bind<MotteRetentionOptions>()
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
                "MotteRetentionOptions requires an interval of at least one minute, a batch of 1 to 1000 rows, at least one batch per pass, and no negative duration.")
            .ValidateOnStart();
        context.Services.TryAddScoped(static provider => new MotteSqlMigrationRunner(
            provider.GetRequiredService<QuickSqlOrm>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetService<ILogger<MotteSqlMigrationRunner>>()));
        context.Services.TryAddSingleton<MotteRetentionRunner>();
        context.Services.AddHostedService<MotteRetentionService>();

        // Scoped so the audit entry names the request or job that opened the boundary.
        context.Services.TryAddScoped<IMotteCrossTenantScope, MotteCrossTenantScope>();
        context.Services.TryAddSingleton<ITenantConnectionStringResolver>(static services =>
            new ConfigurationTenantConnectionStringResolver(
                services.GetRequiredService<IOptions<MotteQuickSqlOptions>>(),
                services.GetService<IConfiguration>()));

        RegisterOrmFromConfiguration(context);
    }

    /// <summary>
    /// Registers the ORM when the configuration names a database, so the usual deployment needs no
    /// data-access code in the host.
    /// </summary>
    /// <remarks>
    /// The section is read directly instead of through the bound options because this runs while the
    /// container is still being built. A registration that is already present is left alone: a host that
    /// called <c>AddMotteQuickSqlOrm</c> first chose its database on purpose.
    /// </remarks>
    [RequiresUnreferencedCode("QuickSql builds entity contracts and translates filter predicates reflectively on the default registration path.")]
    [RequiresDynamicCode("QuickSql compiles entity read and write delegates on the default registration path.")]
    static void RegisterOrmFromConfiguration(MotteModuleContext context)
    {
        var configuration = context.Configuration;
        if (configuration is null)
        {
            return;
        }

        var section = configuration.GetSection(MotteQuickSqlOptions.SectionName);
        if (!Enum.TryParse(section["DbKind"], ignoreCase: true, out DbKind kind)
            || context.Services.Any(static descriptor => descriptor.ServiceType == typeof(QuickSqlOrm)))
        {
            return;
        }

        var connectionString = section["ConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString)
            && section["ConnectionStringName"] is { Length: > 0 } name)
        {
            connectionString = configuration.GetConnectionString(name);
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // Naming a database without saying where it is would otherwise surface as QuickSql's own
            // "connection string is empty" several layers away from the setting that caused it.
            throw new MotteModuleException(
                $"{MotteQuickSqlOptions.SectionName}:DbKind is '{kind}', but no connection string was found. " +
                $"Set {MotteQuickSqlOptions.SectionName}:ConnectionString or ConnectionStringName.");
        }

        context.Services.AddMotteQuickSqlOrm(kind, connectionString, builder =>
        {
            if (Enum.TryParse(section["SchemaSync"], ignoreCase: true, out SchemaSyncPolicy schemaSync))
            {
                builder.SchemaSync = schemaSync;
            }

            if (bool.TryParse(section["ForceSchemaSync"], out var forceSchemaSync))
            {
                builder.ForceSchemaSync = forceSchemaSync;
            }

            if (int.TryParse(section["CommandTimeoutSeconds"], out var commandTimeout))
            {
                builder.CommandTimeoutSeconds = commandTimeout;
            }
        });
    }

    /// <inheritdoc />
    public override ValueTask OnPreApplicationInitializationAsync(
        MotteApplicationContext context,
        CancellationToken cancellationToken)
    {
        // Being in the graph without an ORM to configure is a silent no-op, so it is checked before the
        // host takes traffic. It happens here rather than during composition because a host may call
        // AddMotteQuickSqlOrm after AddMotteApplication.
        using var scope = context.Services.CreateScope();
        if (scope.ServiceProvider.GetService<QuickSqlOrm>() is null)
        {
            throw new InvalidOperationException(
                "MotteQuickSqlModule is in the module graph but no QuickSqlOrm is registered. " +
                $"Set {MotteQuickSqlOptions.SectionName}:DbKind and a connection string, or call AddMotteQuickSqlOrm on the host service collection.");
        }

        return ValueTask.CompletedTask;
    }
}
