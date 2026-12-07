using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using Motte.Conventions;
using Motte.Data;

namespace Motte.QuickSql;

/// <summary>QuickSql implementation of the versioned seed record store.</summary>
[MotteRegisterServices(ServiceLifetime.Scoped, Services = [typeof(IDataSeedVersionStore)])]
public sealed class MotteQuickSqlDataSeedVersionStore(
    QuickSqlOrm orm,
    TimeProvider timeProvider,
    Motte.MultiTenancy.ICurrentTenant? currentTenant = null) : IDataSeedVersionStore
{
    /// <inheritdoc />
    public async ValueTask<bool> HasExecutedAsync(
        string name,
        string version,
        CancellationToken cancellationToken)
    {
        var id = ComputeId(name, version);
        return await orm.Select<MotteDataSeedVersion>()
            .Where(record => record.Id == id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false) is not null;
    }

    /// <inheritdoc />
    public async ValueTask RecordAsync(string name, string version, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        var id = ComputeId(name, version);

        // A seed that ran but crashed before recording is retried, and the retry must not fail on the
        // primary key of the record it is about to write again.
        if (await HasExecutedAsync(name, version, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await orm.Insert(new MotteDataSeedVersion
        {
            Id = id,
            TenantId = currentTenant?.Id,
            Name = name,
            Version = version,
            ExecutedAt = timeProvider.GetUtcNow().UtcDateTime,
        }).ExecuteAffrowsAsync(cancellationToken).ConfigureAwait(false);
    }

    string ComputeId(string name, string version)
    {
        // The ambient tenant is part of the identity, so the same contributor+version may run once per tenant
        // on a shared database instead of once forever.
        var scope = currentTenant?.Id is { } tenant
            ? tenant.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : "host";
        var bytes = Encoding.UTF8.GetBytes($"{name}\n{version}\n{scope}");
        try
        {
            return Convert.ToHexString(SHA256.HashData(bytes));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
