using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuickSql;
using Atrium.MultiTenancy;

namespace Atrium.QuickSql;

/// <summary>Services handed to cross-tenant work: an assembly root built without tenant restrictions.</summary>
public interface IAtriumCrossTenantSession
{
    /// <summary>Gets the ORM instance used for this cross-tenant work.</summary>
    QuickSqlOrm Orm { get; }

    /// <summary>Gets the scope services, so a module context can be resolved for the same root.</summary>
    IServiceProvider Services { get; }
}
