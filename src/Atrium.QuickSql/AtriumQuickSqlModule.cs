using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuickSql;
using QuickSql.Schema;
using Atrium.Data;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.Security;
using Atrium.Uow;

namespace Atrium.QuickSql;

/// <summary>
/// Wires QuickSql as the framework persistence adapter: tenant routing, query filters, soft delete,
/// and audited writes.
/// </summary>
/// <remarks>
/// <para>
/// Two ways to get an ORM, and configuration is the shorter one. A <c>DbKind</c> and a connection string
/// under <c>Atrium:QuickSql</c> make this module register it, so the host writes no data-access line at all;
/// a host whose connection string only code can produce calls
/// <see cref="AtriumQuickSqlServiceCollectionExtensions.AddAtriumQuickSqlOrm(IServiceCollection, DbKind, string, Action{QuickSqlOrmBuilder}?)"/>
/// instead, and a call made there overrides what configuration asked for. Either way this module supplies
/// the contracts the conventions resolve from the request or job scope.
/// </para>
/// <para>
/// The conventions themselves (tenant filters, soft delete, audit stamping, the write guard) are toggles on
/// <see cref="AtriumQuickSqlOptions"/> and therefore configuration, not code.
/// </para>
/// </remarks>
[DependsOn(
    typeof(AtriumDataModule),
    typeof(AtriumMultiTenancyAbstractionsModule),
    typeof(AtriumSecurityModule),
    typeof(AtriumUowModule))]
public sealed class AtriumQuickSqlModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        context.Bind<AtriumQuickSqlOptions>()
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
                "AtriumQuickSqlOptions requires a WorkerId between 0 and 1023 and a positive CommandTimeoutSeconds when set.")
            .ValidateOnStart();

        // One identifier generator per process, shared by every module that assigns entity keys.
        context.Services.TryAddSingleton<global::Atrium.Id.IAtriumIdGenerator>(static provider =>
        {
            var settings = provider.GetRequiredService<IOptions<AtriumQuickSqlOptions>>().Value;
            var workerId = settings.ResolveWorkerId();
            if (settings.WorkerId is null)
            {
                // The derived value is written once at startup: a duplicate-key incident is far easier to
                // read in the log than to reconstruct afterwards from process ids.
                provider.GetService<ILogger<AtriumQuickSqlModule>>()
                    ?.LogInformation("Atrium Snowflake worker identifier derived as {WorkerId}; pin AtriumQuickSqlOptions.WorkerId for a stable identity across restarts.", workerId);
            }

            return new QuickIdGenerator(workerId);
        });
        // Logging is resolved optionally: a host without a pipeline still learns about post-commit
        // failures because the unit of work rethrows them to the caller.
        context.Services.TryAddScoped<IAtriumUnitOfWorkManager>(static provider => new AtriumQuickSqlUnitOfWorkManager(
            provider.GetRequiredService<QuickSqlOrm>(),
            provider.GetService<ILogger<AtriumQuickSqlUnitOfWork>>()));

        // Retention: every module that owns expiring data contributes a participant by convention, so the
        // schedule is the only thing left to configure. The pass itself is a public runner, for a host that
        // turns the schedule off and drives it from a scheduler it already has.
        context.Bind<AtriumRetentionOptions>()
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
                "AtriumRetentionOptions requires an interval of at least one minute, a batch of 1 to 1000 rows, at least one batch per pass, and no negative duration.")
            .ValidateOnStart();
        context.Services.TryAddScoped(static provider => new AtriumSqlMigrationRunner(
            provider.GetRequiredService<QuickSqlOrm>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetService<ILogger<AtriumSqlMigrationRunner>>()));
        context.Services.TryAddSingleton<AtriumRetentionRunner>();
        context.Services.AddHostedService<AtriumRetentionService>();

        // Scoped so the audit entry names the request or job that opened the boundary.
        context.Services.TryAddScoped<IAtriumCrossTenantScope, AtriumCrossTenantScope>();
        context.Services.TryAddSingleton<ITenantConnectionStringResolver>(static services =>
            new ConfigurationTenantConnectionStringResolver(
                services.GetRequiredService<IOptions<AtriumQuickSqlOptions>>(),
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
    /// called <c>AddAtriumQuickSqlOrm</c> first chose its database on purpose.
    /// </remarks>
    [RequiresUnreferencedCode("QuickSql builds entity contracts and translates filter predicates reflectively on the default registration path.")]
    [RequiresDynamicCode("QuickSql compiles entity read and write delegates on the default registration path.")]
    static void RegisterOrmFromConfiguration(AtriumModuleContext context)
    {
        var configuration = context.Configuration;
        if (configuration is null)
        {
            return;
        }

        var section = configuration.GetSection(AtriumQuickSqlOptions.SectionName);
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
            throw new AtriumModuleException(
                $"{AtriumQuickSqlOptions.SectionName}:DbKind is '{kind}', but no connection string was found. " +
                $"Set {AtriumQuickSqlOptions.SectionName}:ConnectionString or ConnectionStringName.");
        }

        context.Services.AddAtriumQuickSqlOrm(kind, connectionString, builder =>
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
        AtriumApplicationContext context,
        CancellationToken cancellationToken)
    {
        // Being in the graph without an ORM to configure is a silent no-op, so it is checked before the
        // host takes traffic. It happens here rather than during composition because a host may call
        // AddAtriumQuickSqlOrm after AddAtriumApplication.
        using var scope = context.Services.CreateScope();
        if (scope.ServiceProvider.GetService<QuickSqlOrm>() is null)
        {
            throw new InvalidOperationException(
                "AtriumQuickSqlModule is in the module graph but no QuickSqlOrm is registered. " +
                $"Set {AtriumQuickSqlOptions.SectionName}:DbKind and a connection string, or call AddAtriumQuickSqlOrm on the host service collection.");
        }

        return ValueTask.CompletedTask;
    }
}
