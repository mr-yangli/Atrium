using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Security.Cryptography;
using System.Text;
using QuickSql;
using Atrium.Data;

namespace Atrium.QuickSql;

/// <summary>Record of a completed one-time data seed on the current database target.</summary>
[Table("AtriumDataSeedVersion")]
public sealed class AtriumDataSeedVersion
{
    /// <summary>Hash of the contributor name and version.</summary>
    [Key]
    [MaxLength(64)]
    public string Id { get; set; } = string.Empty;

    [MaxLength(128)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(64)]
    public string Version { get; set; } = string.Empty;

    public DateTime ExecutedAt { get; set; }
}

/// <summary>QuickSql implementation of the versioned seed record store.</summary>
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

/// <summary>Tells the DbMigrator that the version record table belongs to the data module.</summary>
public sealed class DataSeedVersionSchemaContributor : IQuickSqlSchemaContributor
{
    /// <inheritdoc />
    public void RegisterEntities(QuickSqlOrm orm) => orm.Schemas.Contract<AtriumDataSeedVersion>();
}
