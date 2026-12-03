using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Core.Schema;

namespace Atrium.QuickSql;

/// <summary>
/// Declares which entities a module owns so schema tooling knows they exist.
/// </summary>
/// <remarks>
/// QuickSql registers entities lazily, and structure sync only sees what is already registered. Without
/// a contributor, a sync creates the tables that some earlier query happened to touch and silently skips
/// the rest. Registration is metadata only: a contributor must not open a connection or emit DDL, and it
/// does not decide which database the entities live in.
/// </remarks>
public interface IQuickSqlSchemaContributor
{
    /// <summary>Registers the module's entity types on the ORM entity registry.</summary>
    void RegisterEntities(QuickSqlOrm orm);
}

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
