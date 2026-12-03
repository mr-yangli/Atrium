using QuickSql;
using Atrium.QuickSql;

namespace Atrium.Settings.QuickSql;

/// <summary>Contributes the setting table to schema synchronization.</summary>
public sealed class AtriumSettingsSchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(QuickSqlOrm orm) => orm.Schemas.Contract<AtriumSettingRecord>();
}
