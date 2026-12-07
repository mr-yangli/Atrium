using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuickSql;
using QuickSql.Aop;
using Motte.Data;
using Motte.MultiTenancy;
using Motte.Security;

namespace Motte.QuickSql;

/// <summary>
/// Applies the Motte data conventions to a scoped <see cref="QuickSqlOrm"/> instance.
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
internal static class MotteQuickSqlConventions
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

    internal static MotteWriteConventions Resolve(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<MotteQuickSqlOptions>>().Value;
        // A reviewed cross-tenant session is built without a tenant, which drops both the filter and
        // the write guard; audit stamping still applies.
        var needsTenant = (options.ApplyTenantFilters || options.RejectForeignTenantWrites)
            && !MotteCrossTenantAccess.IsActive;
        return new MotteWriteConventions(
            options,
            needsTenant
                ? services.GetService<ICurrentTenant>() ?? throw new InvalidOperationException(
                    "Tenant aware data access requires ICurrentTenant; register MotteMultiTenancyAbstractionsModule.")
                : null,
            options.ApplyAuditFields ? services.GetService<ICurrentUser>() : null,
            services.GetService<TimeProvider>() ?? TimeProvider.System,
            options.AuditEntityChanges ? () => services.GetService<IMotteEntityChangeSink>() : null);
    }

    static void OnAuditValue(AuditValueEvent args, MotteWriteConventions conventions)
    {
        var options = conventions.Options;
        var isInsert = args.OperationKind == Insert;
        var name = args.Column.MemberName;

        if (name == MotteWriteConventions.TenantIdMember)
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
            if (name == MotteWriteConventions.CreationTimeMember && args.CurrentValue is not DateTime { Ticks: > 0 })
            {
                args.SetValue(now);
            }
            else if (name == MotteWriteConventions.CreatorIdMember && args.CurrentValue is null)
            {
                args.SetValue(conventions.User?.Id);
            }

            return;
        }

        if (name == MotteWriteConventions.ModificationTimeMember)
        {
            args.SetValue(now);
        }
        else if (name == MotteWriteConventions.ModifierIdMember)
        {
            args.SetValue(conventions.User?.Id);
        }
    }

    static void OnEntityWritten(object entity, string operation, MotteWriteConventions conventions)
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
