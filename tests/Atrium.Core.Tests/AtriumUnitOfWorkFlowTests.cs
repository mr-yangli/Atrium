using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Metadata;
using QuickSql.Schema;
using Atrium.Modularity;
using Atrium.QuickSql;
using Atrium.Uow;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Pins the property the migration entry depends on: several units of work, in sequential scopes, on one
/// execution flow. QuickSql keeps its transaction in a flow-local slot, so a finished unit of work must not
/// leave that slot pointing at another ORM instance, or the next scope's Begin is refused as
/// "belongs to another orm instance".
/// </summary>
public sealed class AtriumUnitOfWorkFlowTests : IDisposable
{
    readonly string _database = Path.Combine(Path.GetTempPath(), $"atrium-uowflow-{Guid.NewGuid():N}.db");
    readonly ServiceProvider _provider;

    public AtriumUnitOfWorkFlowTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddLogging();
        services.AddAtriumApplication<UowFlowModule>();
        services.AddAtriumQuickSqlOrm(DbKind.Sqlite, $"Data Source={_database}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });

        _provider = services.BuildServiceProvider();
        using var scope = _provider.CreateScope();
        var orm = scope.ServiceProvider.GetRequiredService<QuickSqlOrm>();
        orm.Schemas.Contract<ProbeRow>();
        orm.SyncStructureAsync().GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_database))
        {
            File.Delete(_database);
        }
    }

    [Fact]
    public async Task ThreeSequentialUnitsOfWorkOnOneFlowEachCommitTheirOwnRow()
    {
        for (long index = 1; index <= 3; index++)
        {
            using var scope = _provider.CreateScope();
            var manager = scope.ServiceProvider.GetRequiredService<IAtriumUnitOfWorkManager>();
            var orm = scope.ServiceProvider.GetRequiredService<QuickSqlOrm>();
            orm.Schemas.Contract<ProbeRow>();

            await using (var unitOfWork = manager.Begin())
            {
                await orm.Insert(new ProbeRow { Id = index, Label = $"row-{index}" })
                    .ExecuteAffrowsAsync(TestContext.Current.CancellationToken)
                    ;
                await unitOfWork.CommitAsync(TestContext.Current.CancellationToken);
            }
        }

        using var check = _provider.CreateScope();
        var rows = await check.ServiceProvider.GetRequiredService<QuickSqlOrm>()
            .Select<ProbeRow>().ToListAsync();
        Assert.Equal(3, rows.Count);
    }

    [Fact]
    public async Task ARolledBackUnitOfWorkDoesNotPoisonTheNextOne()
    {
        using (var scope = _provider.CreateScope())
        {
            var orm = scope.ServiceProvider.GetRequiredService<QuickSqlOrm>();
            orm.Schemas.Contract<ProbeRow>();
            var manager = scope.ServiceProvider.GetRequiredService<IAtriumUnitOfWorkManager>();
            await using var unitOfWork = manager.Begin();
            await orm.Insert(new ProbeRow { Id = 55, Label = "doomed" })
                .ExecuteAffrowsAsync(TestContext.Current.CancellationToken)
                ;
            await unitOfWork.RollbackAsync(TestContext.Current.CancellationToken);
        }

        using var next = _provider.CreateScope();
        var manager2 = next.ServiceProvider.GetRequiredService<IAtriumUnitOfWorkManager>();
        var orm2 = next.ServiceProvider.GetRequiredService<QuickSqlOrm>();
        orm2.Schemas.Contract<ProbeRow>();
        await using (var unitOfWork = manager2.Begin())
        {
            await orm2.Insert(new ProbeRow { Id = 91, Label = "after-rollback" })
                .ExecuteAffrowsAsync(TestContext.Current.CancellationToken)
                ;
            await unitOfWork.CommitAsync(TestContext.Current.CancellationToken);
        }

        using var check = _provider.CreateScope();
        var checkOrm = check.ServiceProvider.GetRequiredService<QuickSqlOrm>();
        checkOrm.Schemas.Contract<ProbeRow>();
        Assert.Empty(await checkOrm.Select<ProbeRow>().Where(static row => row.Id == 55).ToListAsync());
        Assert.Single(await checkOrm.Select<ProbeRow>().Where(static row => row.Id == 91).ToListAsync());
    }

}

[Table("AtriumUowFlowProbe")]
sealed class ProbeRow
{
    [Key]
    [QuickColumn(IsIdentity = TriState.No)]
    public long Id { get; set; }

    public string Label { get; set; } = string.Empty;
}

[DependsOn(typeof(AtriumQuickSqlModule), typeof(AtriumUowModule))]
sealed class UowFlowModule : AtriumModule;
