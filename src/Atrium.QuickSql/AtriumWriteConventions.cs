using QuickSql.Tracking;
using Atrium.Data;
using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.QuickSql;

/// <summary>Shared write rules for the chained and tracked paths.</summary>
internal sealed class AtriumWriteConventions(
    AtriumQuickSqlOptions options,
    ICurrentTenant? tenant,
    ICurrentUser? user,
    TimeProvider clock,
    Func<IAtriumEntityChangeSink?>? entityAuditSinkFactory)
{
    public const string TenantIdMember = nameof(ITenantEntity.TenantId);
    public const string CreationTimeMember = nameof(ICreationAudited.CreationTime);
    public const string CreatorIdMember = nameof(ICreationAudited.CreatorId);
    public const string ModificationTimeMember = nameof(IModificationAudited.ModificationTime);
    public const string ModifierIdMember = nameof(IModificationAudited.ModifierId);

    public AtriumQuickSqlOptions Options { get; } = options;

    public ICurrentTenant? Tenant { get; } = tenant;

    public ICurrentUser? User { get; } = user;

    public TimeProvider Clock { get; } = clock;

    IAtriumEntityChangeSink? _entityAuditSink;
    bool _entityAuditSinkResolved;

    /// <summary>
    /// Audit sink, or <see langword="null"/> when capture is off or no audit module is registered.
    /// </summary>
    /// <remarks>
    /// Resolved on first use rather than in the constructor: these conventions are built while the scoped
    /// <c>QuickSqlOrm</c> is being created, and a sink that writes to the database needs that same ORM, so an
    /// eager lookup re-enters the ORM factory and the container waits on its own in-progress lock forever.
    /// </remarks>
    public IAtriumEntityChangeSink? EntityAuditSink
    {
        get
        {
            if (!_entityAuditSinkResolved)
            {
                _entityAuditSinkResolved = true;
                _entityAuditSink = entityAuditSinkFactory?.Invoke();
            }

            return _entityAuditSink;
        }
    }

    /// <summary>Applies tenant assignment, audit stamps, and the cross-tenant write guard.</summary>
    public void StampInsert(object entity)
    {
        if (entity is ITenantEntity tenantEntity)
        {
            tenantEntity.TenantId = ResolveTenantId(tenantEntity.TenantId, isInsert: true);
        }

        if (!Options.ApplyAuditFields || entity is not ICreationAudited creation)
        {
            return;
        }

        if (creation.CreationTime == default)
        {
            creation.CreationTime = Clock.GetUtcNow().UtcDateTime;
        }

        creation.CreatorId ??= User?.Id;
    }

    /// <summary>
    /// Stamps modification audit on a tracked entity, and forces those columns into the update statement.
    /// </summary>
    /// <remarks>
    /// Dirty detection has already run by the time a save is issued, so a value assigned here would be
    /// skipped unless the column is also marked modified. That is why this lives with the change tracker
    /// rather than in the write hook, which fires after the statement shape is fixed.
    /// </remarks>
    public void StampUpdate(object entity, EntityEntry? entry = null)
    {
        GuardTenant(entity, isInsert: false);
        if (!Options.ApplyAuditFields || entity is not IModificationAudited modification)
        {
            return;
        }

        modification.ModificationTime = Clock.GetUtcNow().UtcDateTime;
        modification.ModifierId = User?.Id;
        if (entry is null)
        {
            return;
        }

        entry.Property(ModificationTimeMember).IsModified = true;
        entry.Property(ModifierIdMember).IsModified = true;
    }

    public void GuardTenant(object entity, bool isInsert)
    {
        if (entity is ITenantEntity tenantEntity)
        {
            tenantEntity.TenantId = ResolveTenantId(tenantEntity.TenantId, isInsert);
        }
    }

    public long? ResolveTenantId(long? declared, bool isInsert)
    {
        if (Tenant is null)
        {
            return declared;
        }

        var ambient = Tenant.Id;
        if (declared is null)
        {
            if (isInsert)
            {
                // A new row without an owner belongs to whoever is creating it.
                return ambient;
            }

            // A host-owned row is not this tenant's to change; letting it through would make an
            // explicitly loaded shared row writable from any tenant scope.
            if (ambient is not null && Options.RejectForeignTenantWrites)
            {
                throw new AtriumTenantIsolationException(
                    "Cannot modify host-owned data from inside a tenant scope.");
            }

            return null;
        }

        if (declared != ambient && Options.RejectForeignTenantWrites)
        {
            throw new AtriumTenantIsolationException(isInsert
                ? "Cannot create a row for another tenant than the current scope."
                : "Cannot modify a row outside the current tenant scope.");
        }

        return declared;
    }
}
