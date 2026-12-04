using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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
/// The host still chooses the database and calls <see cref="AtriumQuickSqlServiceCollectionExtensions"/>;
/// this module supplies the contracts the conventions resolve from the request or job scope.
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
        context.Services.AddOptions<AtriumQuickSqlOptions>()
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
                "AtriumQuickSqlOptions requires a WorkerId between 0 and 1023.")
            .ValidateOnStart();

        // One identifier generator per process, shared by every module that assigns entity keys.
        context.Services.TryAddSingleton<global::Atrium.Id.IAtriumIdGenerator>(static provider =>
        {
            var settings = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<AtriumQuickSqlOptions>>().Value;
            var workerId = settings.ResolveWorkerId();
            if (settings.WorkerId is null)
            {
                // The derived value is written once at startup: a duplicate-key incident is far easier to
                // read in the log than to reconstruct afterwards from process ids.
                provider.GetService<Microsoft.Extensions.Logging.ILogger<AtriumQuickSqlModule>>()
                    ?.LogInformation("Atrium Snowflake worker identifier derived as {WorkerId}; pin AtriumQuickSqlOptions.WorkerId for a stable identity across restarts.", workerId);
            }

            return new QuickIdGenerator(workerId);
        });
        // Logging is resolved optionally: a host without a pipeline still learns about post-commit
        // failures because the unit of work rethrows them to the caller.
        context.Services.TryAddScoped<IAtriumUnitOfWorkManager>(static provider => new AtriumQuickSqlUnitOfWorkManager(
            provider.GetRequiredService<global::QuickSql.QuickSqlOrm>(),
            provider.GetService<Microsoft.Extensions.Logging.ILogger<AtriumQuickSqlUnitOfWork>>()));

        // Scoped so the audit entry names the request or job that opened the boundary.
        context.Services.TryAddScoped<IAtriumCrossTenantScope, AtriumCrossTenantScope>();
        context.Services.TryAddSingleton<ITenantConnectionStringResolver>(static services =>
            new ConfigurationTenantConnectionStringResolver(
                services.GetRequiredService<IOptions<AtriumQuickSqlOptions>>(),
                services.GetService<IConfiguration>()));
    }

    /// <inheritdoc />
    public override ValueTask OnPreApplicationInitializationAsync(
        AtriumApplicationContext context,
        CancellationToken cancellationToken)
    {
        // Being in the graph without an ORM to configure is a silent no-op, so it is checked before the
        // host takes traffic. It happens here rather than during composition because the host usually
        // calls AddAtriumQuickSqlOrm after AddAtriumApplication.
        using var scope = context.Services.CreateScope();
        if (scope.ServiceProvider.GetService<global::QuickSql.QuickSqlOrm>() is null)
        {
            throw new InvalidOperationException(
                "AtriumQuickSqlModule is in the module graph but no QuickSqlOrm is registered. " +
                "Call AddAtriumQuickSqlOrm on the host service collection.");
        }

        return ValueTask.CompletedTask;
    }
}
