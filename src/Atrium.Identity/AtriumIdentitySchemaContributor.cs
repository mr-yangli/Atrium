using Atrium.QuickSql;

namespace Atrium.Identity;

/// <summary>Contributes the identity tables so structure sync sees them.</summary>
public sealed class AtriumIdentitySchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(global::QuickSql.QuickSqlOrm orm)
    {
        orm.Schemas.Contract<AtriumUser>();
        orm.Schemas.Contract<AtriumRole>();
        orm.Schemas.Contract<AtriumUserRole>();
        orm.Schemas.Contract<AtriumPermissionGrantRow>();
        orm.Schemas.Contract<AtriumRefreshToken>();
    }
}
