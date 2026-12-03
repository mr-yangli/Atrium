using Atrium.Modularity;

namespace Atrium.Settings.QuickSql;

/// <summary>
/// Wires the QuickSql setting store. The store and its schema contribution are discovered by the
/// convention scan, so adding this module is the whole registration.
/// </summary>
[DependsOn(typeof(AtriumSettingsModule), typeof(Atrium.QuickSql.AtriumQuickSqlModule))]
public sealed class AtriumSettingsQuickSqlModule : AtriumModule;
