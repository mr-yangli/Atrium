using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Atrium.Data;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.QuickSql;
using Atrium.Security;

namespace Atrium.AuditLogging;

/// <summary>
/// Registers operation and entity-change auditing on top of the QuickSql conventions.
/// </summary>
[DependsOn(
    typeof(AtriumDataModule),
    typeof(AtriumSecurityModule),
    typeof(AtriumMultiTenancyAbstractionsModule),
    typeof(AtriumQuickSqlModule))]
public sealed class AtriumAuditLoggingModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        var services = context.Services;
        services.AddOptions<AtriumAuditLoggingOptions>()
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
                "AtriumAuditLoggingOptions requires MaxValueLength between 16 and 1000.")
            .ValidateOnStart();

        services.TryAddSingleton<IAtriumAuditValueRedactor, AtriumAuditValueRedactor>();
        services.AddSingleton<IQuickSqlSchemaContributor, AtriumAuditLoggingSchemaContributor>();

        // One scoped instance serves as the change sink, the writer, and the unit of work participant.
        services.TryAddScoped<AtriumAuditLogWriter>();
        services.TryAddScoped<IAtriumAuditLogWriter>(static provider => provider.GetRequiredService<AtriumAuditLogWriter>());
        services.TryAddScoped<IAtriumEntityChangeSink>(static provider => provider.GetRequiredService<AtriumAuditLogWriter>());
        services.TryAddScoped<IAtriumAuditLogQueryService, AtriumAuditLogQueryService>();
    }
}
