using Motte.QuickSql;

namespace Motte.Identity;

/// <summary>Contributes the identity tables so structure sync sees them.</summary>
public sealed class MotteIdentitySchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(global::QuickSql.QuickSqlOrm orm)
    {
        orm.Schemas.Contract<MotteUser>();
        orm.Schemas.Contract<MotteRole>();
        orm.Schemas.Contract<MotteUserRole>();
        orm.Schemas.Contract<MottePermissionGrantRow>();
        orm.Schemas.Contract<MotteRefreshToken>();
    }
}
