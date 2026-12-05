using Microsoft.Extensions.DependencyInjection;
using Atrium.Conventions;

namespace Atrium.QuickSql;

/// <summary>
/// Declares the versioned SQL scripts a module needs applied to every database it runs against.
/// </summary>
/// <remarks>
/// <para>
/// Schema sync aligns entity contracts to the database; it cannot express data repair, a split column with a
/// backfill, an index that must exist before a release, or a drop that has to happen one release after the
/// code stopped reading it. Those are scripts, and scripts need ordering plus proof that the one which ran is
/// the one that was reviewed — which is what the recorded checksum gives.
/// </para>
/// <para>
/// The contributor is a collection contract so several modules each bring their own ordered set, and one
/// module's history is independent of another's: two teams adding a version <c>0007</c> in the same release
/// is normal, and the run key is per contributor for that reason.
/// </para>
/// </remarks>
[AtriumCollectionContract(ServiceLifetime.Singleton)]
public interface IAtriumSqlMigrationContributor
{
    /// <summary>Owner of the history, usually the module name; versions are unique within it.</summary>
    string Name { get; }

    /// <summary>
    /// Every script this module ships, in any order — the runner sorts by version and validates what it finds.
    /// </summary>
    IReadOnlyList<AtriumSqlMigration> GetMigrations();
}
