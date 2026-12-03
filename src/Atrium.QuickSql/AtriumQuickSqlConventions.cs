using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuickSql;
using QuickSql.Aop;
using QuickSql.Tracking;
using Atrium.Data;
using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.QuickSql;

/// <summary>
/// Applies the Atrium data conventions to a scoped <see cref="QuickSqlOrm"/> instance.
/// </summary>
/// <remarks>
/// <para>
/// QuickSql reaches tenant rows through disjoint write paths, so each needs its own hook: chained
/// writes report columns through <c>AuditValue</c>, tracked <c>SaveChanges</c> writes name the entity
/// through <c>EntityWritten</c>, and dirty detection happens before either. Global filters constrain
/// reads, chained updates, and chained deletes; they do not constrain <c>SaveChanges</c> or raw SQL,
/// which is why the entity path carries its own tenant check.
/// </para>
/// <para>
/// Registration keys are interfaces, so one filter and one behavior cover every implementing entity
/// instead of a per-type list that silently misses a new table.
/// </para>
/// </remarks>
internal static class AtriumQuickSqlConventions
{
    const string Insert = "insert";
    const string Update = "update";

    internal static void Apply(IServiceProvider services, QuickSqlOrm orm)
    {
        var conventions = Resolve(services);
        var options = conventions.Options;

        if (options.ApplyTenantFilters && conventions.Tenant is not null)
        {
            // Mandatory so no query chain can drop the tenant predicate.
            orm.Filters.Add<ITenantEntity>(entity => entity.TenantId == conventions.Tenant.Id, mandatory: true);
        }

        if (options.ApplySoftDelete)
        {
            // The behavior rewrites deletes; reads need their own filter, which hosts may bypass.
            orm.Filters.Add<ISoftDelete>(entity => !entity.IsDeleted);
            orm.Behaviors.SoftDelete<ISoftDelete>(
                entity => entity.IsDeleted,
                entity => entity.DeletedAt,
                () => conventions.Clock.GetUtcNow().UtcDateTime);
        }

        if (options.ApplyAuditFields || options.RejectForeignTenantWrites)
        {
            orm.Aop.AuditValue += args => OnAuditValue(args, conventions);
            orm.Aop.EntityWritten += args => OnEntityWritten(args.Entity, args.OperationKind, conventions);
        }
    }

    internal static AtriumWriteConventions Resolve(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<AtriumQuickSqlOptions>>().Value;
        // A reviewed cross-tenant session is built without a tenant, which drops both the filter and
        // the write guard; audit stamping still applies.
        var needsTenant = (options.ApplyTenantFilters || options.RejectForeignTenantWrites)
            && !AtriumCrossTenantAccess.IsActive;
        return new AtriumWriteConventions(
            options,
            needsTenant
                ? services.GetService<ICurrentTenant>() ?? throw new InvalidOperationException(
                    "Tenant aware data access requires ICurrentTenant; register AtriumMultiTenancyAbstractionsModule.")
                : null,
            options.ApplyAuditFields ? services.GetService<ICurrentUser>() : null,
            services.GetService<TimeProvider>() ?? TimeProvider.System,
            options.AuditEntityChanges ? services.GetService<IAtriumEntityChangeSink>() : null);
    }

    static void OnAuditValue(AuditValueEvent args, AtriumWriteConventions conventions)
    {
        var options = conventions.Options;
        var isInsert = args.OperationKind == Insert;
        var name = args.Column.MemberName;

        if (name == AtriumWriteConventions.TenantIdMember)
        {
            args.SetValue(conventions.ResolveTenantId(args.CurrentValue as long?, isInsert));
            return;
        }

        if (!options.ApplyAuditFields)
        {
            return;
        }

        var now = conventions.Clock.GetUtcNow().UtcDateTime;
        if (isInsert)
        {
            if (name == AtriumWriteConventions.CreationTimeMember && args.CurrentValue is not DateTime { Ticks: > 0 })
            {
                args.SetValue(now);
            }
            else if (name == AtriumWriteConventions.CreatorIdMember && args.CurrentValue is null)
            {
                args.SetValue(conventions.User?.Id);
            }

            return;
        }

        if (name == AtriumWriteConventions.ModificationTimeMember)
        {
            args.SetValue(now);
        }
        else if (name == AtriumWriteConventions.ModifierIdMember)
        {
            args.SetValue(conventions.User?.Id);
        }
    }

    static void OnEntityWritten(object entity, string operation, AtriumWriteConventions conventions)
    {
        var isInsert = operation == Insert;

        // Stamping here still reaches an INSERT, whose values are read after this hook fires.
        // The update path needs the DbContext pass instead, because its SET list is already fixed.
        if (isInsert)
        {
            conventions.StampInsert(entity);
        }
        else
        {
            conventions.GuardTenant(entity, isInsert: false);
        }
    }
}

/// <summary>Shared write rules for the chained and tracked paths.</summary>
internal sealed class AtriumWriteConventions(
    AtriumQuickSqlOptions options,
    ICurrentTenant? tenant,
    ICurrentUser? user,
    TimeProvider clock,
    IAtriumEntityChangeSink? entityAuditSink)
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

    /// <summary>Audit sink, or <see langword="null"/> when capture is off or no audit module is registered.</summary>
    public IAtriumEntityChangeSink? EntityAuditSink { get; } = entityAuditSink;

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
