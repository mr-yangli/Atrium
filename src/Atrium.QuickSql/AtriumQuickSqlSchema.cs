using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Core.Schema;

namespace Atrium.QuickSql;

/// <summary>Runs schema contributors and applies structure sync for one database target.</summary>
public static class AtriumQuickSqlSchema
{
    /// <summary>
    /// Registers every contributed entity and synchronizes the structure of the database that the
    /// current scope routes to. Call it from a migrator or a development startup, never from a request.
    /// </summary>
    /// <remarks>
    /// For <see cref="MultiTenancy.TenantStorageMode.DatabasePerTenant"/>, run this once per tenant so
    /// each database reaches the same shape; the ambient tenant decides the connection.
    /// </remarks>
    public static async Task<SchemaSyncResult> SyncStructureAsync(
        IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        using var scope = services.CreateScope();
        var orm = RequireOrm(scope.ServiceProvider);
        RegisterEntities(scope.ServiceProvider, orm);
        return await orm.SyncStructureAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Registers contributed entities without touching a database, for script generation.</summary>
    public static void RegisterEntities(IServiceProvider services, QuickSqlOrm orm)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(orm);
        foreach (var contributor in services.GetServices<IQuickSqlSchemaContributor>())
        {
            contributor.RegisterEntities(orm);
        }
    }

    static QuickSqlOrm RequireOrm(IServiceProvider scopeServices)
        => scopeServices.GetService<QuickSqlOrm>()
            ?? throw new InvalidOperationException(
                "No QuickSqlOrm is registered; call AddAtriumQuickSqlOrm on the host service collection.");
}
