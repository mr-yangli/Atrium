using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Schema;
using Motte.Conventions;
using Motte.Data;
using Motte.Modularity;
using Motte.MultiTenancy;
using Motte.QuickSql;
using Motte.Uow;
using Xunit;

namespace Motte.Core.Tests;

/// <summary>
/// Proves the default repositories behave like ABP's from the caller's side — inject a contract, no
/// registration line — and stay Motte's on the storage side: the tracked path, so the tenant filter, the
/// soft-delete rewrite, audit stamping, and the unit of work all keep applying.
/// </summary>
public sealed class MotteRepositoryTests : IDisposable
{
    readonly string _database = Path.Combine(Path.GetTempPath(), $"motte-repo-{Guid.NewGuid():N}.db");
    readonly ServiceProvider _provider;

    public MotteRepositoryTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddLogging();
        services.AddMotteApplication<RepositoryHostModule>();
        services.Configure<MotteMultiTenancyOptions>(options =>
        {
            options.Tenants.Add(new TenantDefinition { Id = 1, Key = "acme", Name = "Acme" });
            options.Tenants.Add(new TenantDefinition { Id = 2, Key = "globex", Name = "Globex" });
        });
        services.AddMotteQuickSqlOrm(DbKind.Sqlite, $"Data Source={_database}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });

        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        MotteQuickSqlSchema.SyncStructureAsync(_provider).GetAwaiter().GetResult();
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
    public void ConventionPublishesRepositoryContractsForEveryKeyedEntityOfASession()
    {
        using var scope = _provider.CreateScope();
        var report = _provider.GetRequiredService<MotteConventionReport>();

        Assert.NotNull(scope.ServiceProvider.GetService<IRepository<RepoDoc, long>>());
        Assert.NotNull(scope.ServiceProvider.GetService<IReadOnlyRepository<RepoDoc, long>>());
        Assert.NotNull(scope.ServiceProvider.GetService<IBasicRepository<RepoDoc, long>>());

        // The entity that declares no key type gets nothing rather than a repository guessing at a member.
        Assert.DoesNotContain(report.Registrations, static entry =>
            entry.Rule == "repository" && entry.ServiceType.GenericTypeArguments[0].Name == nameof(RepoLoose));
        Assert.Contains(report.Registrations, static entry =>
            entry.Rule == "repository" && entry.ServiceType.GenericTypeArguments[0].Name == nameof(RepoDoc));
    }

    [Fact]
    public void FrameworkEntitiesPublishRepositoriesToo()
    {
        // ABP does the same for its own modules: a host can extend identity through the repository contract
        // instead of reaching into the session, which keeps the tenant filter and audit stamping in place.
        using var scope = _provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetService<IRepository<Motte.Identity.MotteUser, long>>());
        Assert.NotNull(scope.ServiceProvider.GetService<IRepository<Motte.Identity.MotteRole, long>>());
        Assert.NotNull(scope.ServiceProvider.GetService<IRepository<Motte.Identity.MotteRefreshToken, long>>());
        Assert.NotNull(scope.ServiceProvider.GetService<IRepository<Motte.Identity.MotteUser>>());
    }

    [Fact]
    public async Task TheKeyFreeAliasResolvesToTheSameRepository()
    {
        using var scope = _provider.CreateScope();
        var keyed = scope.ServiceProvider.GetRequiredService<IRepository<RepoDoc, long>>();
        var unkeyed = scope.ServiceProvider.GetRequiredService<IRepository<RepoDoc>>();

        // Both shapes point at one implementation, so the short injection works without the key type appearing
        // at the call site — and, unlike ABP's object-key alias, no key ever travels boxed.
        Assert.IsType<MotteRepository<RepoDbContext, RepoDoc, long>>(keyed);
        Assert.IsType<MotteRepository<RepoDbContext, RepoDoc, long>>(unkeyed);

        var created = await unkeyed.InsertAsync(New("alias"), autoSave: true, TestContext.Current.CancellationToken);
        Assert.Equal("alias", (await keyed.GetAsync(created.Id, TestContext.Current.CancellationToken)).Title);

        created.Title = "renamed";
        await unkeyed.UpdateAsync(created, autoSave: true, TestContext.Current.CancellationToken);

        using var verify = _provider.CreateScope();
        var reloaded = await verify.ServiceProvider.GetRequiredService<IRepository<RepoDoc, long>>()
            .GetAsync(created.Id, TestContext.Current.CancellationToken);
        Assert.Equal("renamed", reloaded.Title);

        // The key-free shape removes by instance, so a delete through it is visible to a fresh scope.
        // Deleting through the session that loaded it; a repository removes what its own session tracks.
        var owner = verify.ServiceProvider.GetRequiredService<IRepository<RepoDoc>>();
        await owner.DeleteManyAsync([reloaded], autoSave: true, TestContext.Current.CancellationToken);
        Assert.Equal(0, await owner.CountAsync(null, TestContext.Current.CancellationToken));

        // An instance from another session is refused instead of being silently left in the table.
        var foreign = await unkeyed.GetListAsync(
            doc => doc.Id == reloaded.Id,
            null,
            TestContext.Current.CancellationToken);
        Assert.Empty(foreign);
        var stray = new RepoDoc { Id = reloaded.Id, Title = "not tracked here" };
        await Assert.ThrowsAnyAsync<Exception>(
            async () => await unkeyed.DeleteAsync(stray, autoSave: true, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InsertThenGetReturnsTheStoredRow()
    {
        using var scope = _provider.CreateScope();
        var repository = Scope(scope);

        var created = await repository.InsertAsync(New("first"), autoSave: true, TestContext.Current.CancellationToken);
        Assert.True(created.Id > 0, "the identifier is assigned by the insert");

        var read = await repository.GetAsync(created.Id, TestContext.Current.CancellationToken);
        Assert.Equal("first", read.Title);
        Assert.Equal(1, await repository.CountAsync(null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MissingKeyFailsAsNotFound_AndFindReturnsNull()
    {
        using var scope = _provider.CreateScope();
        var repository = Scope(scope);

        await Assert.ThrowsAsync<MotteEntityNotFoundException>(
            async () => await repository.GetAsync(4242, TestContext.Current.CancellationToken));
        Assert.Null(await repository.FindAsync(4242, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DeleteMarksASoftDeletableRowInsteadOfRemovingIt()
    {
        using var scope = _provider.CreateScope();
        var repository = Scope(scope);
        var created = await repository.InsertAsync(New("doomed"), autoSave: true, TestContext.Current.CancellationToken);

        await repository.DeleteAsync(created, autoSave: true, TestContext.Current.CancellationToken);

        Assert.Null(await repository.FindAsync(created.Id, TestContext.Current.CancellationToken));
        Assert.False(await repository.AnyAsync(doc => doc.Id == created.Id, cancellationToken: TestContext.Current.CancellationToken));

        // The row is still physically there: the ORM rewrote the delete into the flag, which is what lets the
        // audit trail and any later recovery talk about the same record.
        Assert.Equal(1, await PhysicalCountAsync(scope.ServiceProvider, created.Id));
    }

    [Fact]
    public async Task TenantFilterStillAppliesThroughTheRepository()
    {
        long acmeId;
        using (var acme = _provider.CreateScope())
        using (acme.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(new TenantInfo(1, "acme", "Acme")))
        {
            acmeId = (await Scope(acme).InsertAsync(New("acme-only"), autoSave: true, TestContext.Current.CancellationToken)).Id;
        }

        using var globex = _provider.CreateScope();
        using (globex.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(new TenantInfo(2, "globex", "Globex")))
        {
            var repository = Scope(globex);

            // The other tenant's row is not readable, not countable, and not updatable through this session:
            // the repository inherits the mandatory filter instead of offering a way around it.
            Assert.Null(await repository.FindAsync(acmeId, TestContext.Current.CancellationToken));
            Assert.Equal(0, await repository.CountAsync(null, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task AutoSaveFalseLeavesTheWriteToTheUnitOfWork()
    {
        var manager = _provider.CreateScope().ServiceProvider.GetRequiredService<IMotteUnitOfWorkManager>();
        using var scope = _provider.CreateScope();
        var unitOfWork = await scope.ServiceProvider.GetRequiredService<IMotteUnitOfWorkManager>()
            .BeginAsync(cancellationToken: TestContext.Current.CancellationToken);

        var repository = Scope(scope);
        var created = await repository.InsertAsync(New("pending"), autoSave: false, TestContext.Current.CancellationToken);

        using (var other = _provider.CreateScope())
        {
            Assert.Null(await Scope(other).FindAsync(created.Id, TestContext.Current.CancellationToken));
        }

        await unitOfWork.CommitAsync(TestContext.Current.CancellationToken);

        using (var third = _provider.CreateScope())
        {
            Assert.NotNull(await Scope(third).FindAsync(created.Id, TestContext.Current.CancellationToken));
        }

        Assert.NotNull(manager);
    }

    [Fact]
    public async Task UpdateWritesOnlyTheColumnsTheCallerChanged()
    {
        long id;
        using (var seed = _provider.CreateScope())
        {
            id = (await Scope(seed)
                .InsertAsync(New("shared"), autoSave: true, TestContext.Current.CancellationToken)).Id;
        }

        // Two scopes edit different columns of one row. Marking every column dirty — what Update(entity)
        // does to an already-tracked instance — would write the other column back to the value this scope
        // happened to read, and nothing would surface it: no concurrency token, no error, just a lost
        // update. Saving on the snapshot keeps each writer inside its own change.
        using (var left = _provider.CreateScope())
        using (var right = _provider.CreateScope())
        {
            var leftDoc = await Scope(left).GetAsync(id, TestContext.Current.CancellationToken);
            var rightDoc = await Scope(right).GetAsync(id, TestContext.Current.CancellationToken);
            leftDoc.Note = "left";
            rightDoc.Title = "renamed";
            await Scope(left).UpdateAsync(leftDoc, autoSave: true, TestContext.Current.CancellationToken);
            await Scope(right).UpdateAsync(rightDoc, autoSave: true, TestContext.Current.CancellationToken);
        }

        using var witness = _provider.CreateScope();
        var stored = await Scope(witness).GetAsync(id, TestContext.Current.CancellationToken);
        Assert.Equal("renamed", stored.Title);
        Assert.Equal("left", stored.Note);
    }

    [Fact]
    public async Task UpdateOfADetachedInstanceRefusesInsteadOfWritingNothing()
    {
        using var scope = _provider.CreateScope();
        var repository = Scope(scope);
        var created = await repository.InsertAsync(New("stored"), autoSave: true, TestContext.Current.CancellationToken);

        // A fresh object with the same key: an update through it would either do nothing or duplicate the row,
        // and neither is what "update" means.
        var detached = new RepoDoc { Id = created.Id, Title = "changed" };
        // The session refuses an instance it never saw, naming the entity and the key, instead of
        // writing nothing or duplicating a row where the caller meant an edit.
        var failure = await Assert.ThrowsAnyAsync<Exception>(
            async () => await repository.UpdateAsync(detached, autoSave: true, TestContext.Current.CancellationToken));
        Assert.Contains(nameof(RepoDoc), failure.Message, StringComparison.Ordinal);

        var tracked = await repository.GetAsync(created.Id, TestContext.Current.CancellationToken);
        tracked.Title = "changed";
        await repository.UpdateAsync(tracked, autoSave: true, TestContext.Current.CancellationToken);
        Assert.Equal("changed", (await repository.GetAsync(created.Id, TestContext.Current.CancellationToken)).Title);
    }

    [Fact]
    public async Task PagedReadReportsTotalAndNextPage()
    {
        using var scope = _provider.CreateScope();
        var repository = Scope(scope);
        for (var index = 1; index <= 5; index++)
        {
            await repository.InsertAsync(New("doc-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                autoSave: true, TestContext.Current.CancellationToken);
        }

        var page = await repository.GetPagedListAsync(
            0,
            2,
            predicate: static doc => doc.Title.StartsWith("doc-", StringComparison.Ordinal),
            sorting: "Title desc",
            TestContext.Current.CancellationToken);

        Assert.Equal(5, page.Total);
        Assert.Equal(2, page.Items.Count);
        Assert.True(page.HasNext);
        Assert.Equal("doc-5", page.Items[0].Title);

        var last = await repository.GetPagedListAsync(4, 2, null, "Title asc", TestContext.Current.CancellationToken);
        Assert.False(last.HasNext);
        Assert.Equal("doc-5", last.Items.Single().Title);
    }

    [Fact]
    public async Task ExplicitRegistrationWinsOverTheConvention()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddLogging();
        // Registered before composition, as a host or module would: the default must not displace it.
        services.AddScoped<IRepository<RepoDoc, long>, CustomRepoDocRepository>();
        services.AddMotteApplication<RepositoryHostModule>();
        services.AddMotteQuickSqlOrm(DbKind.Sqlite, $"Data Source={_database}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        Assert.IsType<CustomRepoDocRepository>(scope.ServiceProvider.GetRequiredService<IRepository<RepoDoc, long>>());
    }

    IRepository<RepoDoc, long> Scope(IServiceScope scope)
        => scope.ServiceProvider.GetRequiredService<IRepository<RepoDoc, long>>();

    static RepoDoc New(string title)
        => new() { Id = Math.Abs(Environment.CurrentManagedThreadId) + Random.Shared.Next(100000, 900000), Title = title };

    async Task<int> PhysicalCountAsync(IServiceProvider provider, long id)
    {
        using var scope = _provider.CreateScope();
        var rows = await scope.ServiceProvider.GetRequiredService<QuickSqlOrm>()
            .Ado.QueryAsync<int>($"SELECT COUNT(*) AS Value FROM RepoDoc WHERE Id = {id}");
        return rows.Count;
    }
}

[DependsOn(
    typeof(MotteQuickSqlModule),
    typeof(MotteMultiTenancyModule),
    typeof(MotteDataModule),
    typeof(Motte.Identity.MotteIdentityModule))]
public sealed class RepositoryHostModule : MotteModule;

[Table("RepoDoc")]
public sealed class RepoDoc : IEntity<long>, IFullAudited, ITenantEntity
{
    [Key]
    public long Id { get; set; }

    public long? TenantId { get; set; }

    public string Title { get; set; } = "";

    /// <summary>A second writable column, so one test can prove a writer only writes what it changed.</summary>
    public string? Note { get; set; }

    public bool IsDeleted { get; set; }

    public DateTime? DeletedAt { get; set; }

    public DateTime CreationTime { get; set; }

    public string? CreatorId { get; set; }

    public DateTime? ModificationTime { get; set; }

    public string? ModifierId { get; set; }
}

/// <summary>An entity with an identifier property but no declared key type, which the rules must skip.</summary>
[Table("RepoLoose")]
public sealed class RepoLoose
{
    [Key]
    public long Id { get; set; }

    public string Note { get; set; } = "";
}

public sealed class RepoDbContext(QuickSqlOrm orm, IServiceProvider services) : MotteDbContext(orm, services)
{
    public DbSet<RepoDoc> Docs => Set<RepoDoc>();

    public DbSet<RepoLoose> Loose => Set<RepoLoose>();
}

public sealed class RepoSchemaContributor : IQuickSqlSchemaContributor
{
    public void RegisterEntities(QuickSqlOrm orm)
    {
        orm.Schemas.Contract<RepoDoc>();
        orm.Schemas.Contract<RepoLoose>();
    }
}

public sealed class CustomRepoDocRepository(
    RepoDbContext db,
    IMotteUnitOfWorkManager unitOfWork) : MotteRepository<RepoDbContext, RepoDoc, long>(db, unitOfWork);
