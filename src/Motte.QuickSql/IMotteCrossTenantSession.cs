using QuickSql;

namespace Motte.QuickSql;

/// <summary>Services handed to cross-tenant work: an assembly root built without tenant restrictions.</summary>
public interface IMotteCrossTenantSession
{
    /// <summary>Gets the ORM instance used for this cross-tenant work.</summary>
    QuickSqlOrm Orm { get; }

    /// <summary>Gets the scope services, so a module context can be resolved for the same root.</summary>
    IServiceProvider Services { get; }
}
