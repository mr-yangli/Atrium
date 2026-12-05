using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using Atrium.Conventions;
using Atrium.Id;

namespace Atrium.Settings.QuickSql;

/// <summary>
/// QuickSql backed setting store. Reads are keyed by the owner key, so the host, tenant and subject levels
/// share one table and one index instead of three lookup paths that can drift apart.
/// </summary>
[AtriumRegisterServices(ServiceLifetime.Scoped, Services = [typeof(IAtriumSettingStore)])]
public sealed class AtriumQuickSqlSettingStore(
    QuickSqlOrm orm,
    IAtriumIdGenerator ids,
    TimeProvider timeProvider) : IAtriumSettingStore
{
    /// <summary>Creates a store using the system clock.</summary>
    public AtriumQuickSqlSettingStore(QuickSqlOrm orm, IAtriumIdGenerator ids)
        : this(orm, ids, TimeProvider.System)
    {
    }

    /// <summary>Reads one override at the exact owner level, because falling back here would erase the difference between 'the tenant never chose a value' and 'the tenant chose the default', which is the only way a delete can restore the level above.</summary>
    public async ValueTask<string?> GetAsync(
        string name,
        long? tenantId,
        string? userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var owner = OwnerKey(tenantId, userId);
        var row = await orm.Select<AtriumSettingRecord>()
            .Where(record => record.Name == name && record.OwnerKey == owner)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return row?.Value;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<AtriumSettingValue>> GetAllAsync(
        long? tenantId,
        string? userId,
        CancellationToken cancellationToken = default)
    {
        var host = OwnerKey(null, null);
        var tenant = OwnerKey(tenantId, null);
        var query = orm.Select<AtriumSettingRecord>();
        query = userId is null
            ? query.Where(record => record.OwnerKey == host || record.OwnerKey == tenant)
            : query.Where(record => record.OwnerKey == host
                || record.OwnerKey == tenant
                || record.OwnerKey == OwnerKey(tenantId, userId));

        var rows = await query.ToListAsync(cancellationToken).ConfigureAwait(false);

        var result = new List<AtriumSettingValue>(rows.Count);
        foreach (var row in rows)
        {
            result.Add(new AtriumSettingValue(row.Name, row.Value, row.TenantId, row.UserId));
        }

        return result;
    }

    /// <inheritdoc />
    public async ValueTask SetAsync(
        string name,
        string value,
        long? tenantId,
        string? userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        var owner = OwnerKey(tenantId, userId);
        var existing = await orm.Select<AtriumSettingRecord>()
            .Where(record => record.Name == name && record.OwnerKey == owner)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        var now = timeProvider.GetUtcNow().UtcDateTime;

        if (existing is null)
        {
            await orm.Insert(new AtriumSettingRecord
            {
                Id = ids.NextId(),
                Name = name,
                OwnerKey = owner,
                TenantId = tenantId,
                UserId = userId,
                Value = value,
                CreatedAt = now,
            }).ExecuteAffrowsAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        // The unique index is the safety net; this update is the normal path, so a repeat write stays one row.
        await orm.Update<AtriumSettingRecord>()
            .Set(record => record.Value, value)
            .Set(record => record.ModifiedAt, now)
            .Where(record => record.Id == existing.Id)
            .ExecuteAffrowsAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DeleteAsync(
        string name,
        long? tenantId,
        string? userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var owner = OwnerKey(tenantId, userId);
        await orm.Delete<AtriumSettingRecord>()
            .Where(record => record.Name == name && record.OwnerKey == owner)
            .ExecuteAffrowsAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    static string OwnerKey(long? tenantId, string? userId)
        => (tenantId, userId) switch
        {
            (null, null) => "host",
            // A single-tenant deployment still has subject preferences, and those rows must not be refused
            // just because there is no tenant to key them by.
            (null, not null) => $"u:{userId}",
            (_, null) => $"t:{tenantId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            (_, not null) => $"t:{tenantId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}:u:{userId}",
        };
}
