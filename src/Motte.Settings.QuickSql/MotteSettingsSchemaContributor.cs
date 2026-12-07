using QuickSql;
using Motte.QuickSql;

namespace Motte.Settings.QuickSql;

/// <summary>Contributes the setting table to schema synchronization.</summary>
public sealed class MotteSettingsSchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(QuickSqlOrm orm) => orm.Schemas.Contract<MotteSettingRecord>();
}
