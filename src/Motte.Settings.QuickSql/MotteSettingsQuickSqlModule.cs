using Motte.Modularity;

namespace Motte.Settings.QuickSql;

/// <summary>
/// Wires the QuickSql setting store. The store and its schema contribution are discovered by the
/// convention scan, so adding this module is the whole registration.
/// </summary>
[DependsOn(typeof(MotteSettingsModule), typeof(Motte.QuickSql.MotteQuickSqlModule))]
public sealed class MotteSettingsQuickSqlModule : MotteModule;
