using QuickSql;

using Atrium.Conventions;
using Microsoft.Extensions.DependencyInjection;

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
[AtriumCollectionContract(ServiceLifetime.Singleton)]
public interface IQuickSqlSchemaContributor
{
    /// <summary>Registers the module's entity types on the ORM entity registry.</summary>
    void RegisterEntities(QuickSqlOrm orm);
}
