using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using Atrium.Conventions;
using Atrium.Data;

namespace Atrium.QuickSql;

/// <summary>QuickSql implementation of the versioned seed record store.</summary>
[AtriumRegisterServices(ServiceLifetime.Scoped, Services = [typeof(IDataSeedVersionStore)])]
public sealed class AtriumQuickSqlDataSeedVersionStore(QuickSqlOrm orm, TimeProvider timeProvider) : IDataSeedVersionStore
{
    /// <inheritdoc />
    public async ValueTask<bool> HasExecutedAsync(
        string name,
        string version,
        CancellationToken cancellationToken)
    {
        var id = ComputeId(name, version);
        return await orm.Select<AtriumDataSeedVersion>()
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

        await orm.Insert(new AtriumDataSeedVersion
        {
            Id = id,
            Name = name,
            Version = version,
            ExecutedAt = timeProvider.GetUtcNow().UtcDateTime,
        }).ExecuteAffrowsAsync(cancellationToken).ConfigureAwait(false);
    }

    static string ComputeId(string name, string version)
    {
        var bytes = Encoding.UTF8.GetBytes($"{name}\n{version}");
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
