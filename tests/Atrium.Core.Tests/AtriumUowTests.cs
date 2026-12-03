using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Schema;
using Atrium.Modularity;
using Atrium.QuickSql;
using Atrium.Uow;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Verifies commit/rollback semantics against a live SQLite database: mocking the ORM cannot prove that
/// several tracked contexts share one session transaction.
/// </summary>
public sealed class AtriumUowTests : IDisposable
{
    readonly string _database = Path.Combine(Path.GetTempPath(), $"atrium-uow-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (File.Exists(_database))
                {
                    File.Delete(_database);
                }

                return;
            }
            catch (IOException)
            {
                Thread.Sleep(50);
            }
        }
    }

    [Fact]
    public async Task Commit_WritesEveryEnlistedContextAsOneBatch()
    {
        using var provider = await BuildProviderAsync();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var orm = services.GetRequiredService<QuickSqlOrm>();
        var manager = services.GetRequiredService<IAtriumUnitOfWorkManager>();
        await using var first = new FirstDocContext(orm, services);
        await using var second = new SecondDocContext(orm, services);

        await using (var unitOfWork = manager.Begin())
        {
            Assert.Same(unitOfWork, manager.Current);
            unitOfWork.Enlist(first);
            unitOfWork.Enlist(second);
            first.Docs.Add(new TestDoc { Title = "from-first" });
            second.Docs.Add(new TestDoc { Title = "from-second" });

            await unitOfWork.CommitAsync();

            Assert.True(unitOfWork.IsCommitted);
            Assert.True(unitOfWork.IsCompleted);
            Assert.Null(manager.Current);
        }

        Assert.Equal(["from-first", "from-second"], await ReadTitlesAsync(provider));
    }

    [Fact]
    public async Task Rollback_RemovesWritesAndClearsTrackedState()
    {
        using var provider = await BuildProviderAsync();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var orm = services.GetRequiredService<QuickSqlOrm>();
        var manager = services.GetRequiredService<IAtriumUnitOfWorkManager>();
        await using var first = new FirstDocContext(orm, services);
        await using var second = new SecondDocContext(orm, services);

        await using (var unitOfWork = manager.Begin())
        {
            unitOfWork.Enlist(first);
            unitOfWork.Enlist(second);
            first.Docs.Add(new TestDoc { Title = "discard-first" });
            second.Docs.Add(new TestDoc { Title = "discard-second" });

            await unitOfWork.RollbackAsync();

            Assert.False(unitOfWork.IsCommitted);
            Assert.True(unitOfWork.IsCompleted);
            Assert.Empty(first.ChangeTracker.Entries());
            Assert.Empty(second.ChangeTracker.Entries());
        }

        Assert.Empty(await ReadTitlesAsync(provider));
    }

    [Fact]
    public async Task Dispose_WithoutCommitRollsBackSavedParticipants()
    {
        using var provider = await BuildProviderAsync();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var orm = services.GetRequiredService<QuickSqlOrm>();
        var manager = services.GetRequiredService<IAtriumUnitOfWorkManager>();
        await using var context = new FirstDocContext(orm, services);

        await using (var unitOfWork = manager.Begin())
        {
            unitOfWork.Enlist(context);
            context.Docs.Add(new TestDoc { Title = "not-committed" });
            await unitOfWork.SaveChangesAsync();
        }

        Assert.Empty(await ReadTitlesAsync(provider));
        Assert.Null(manager.Current);
    }

    [Fact]
    public async Task CommitFailure_RollsBackEarlierParticipantsAndPreservesTheOriginalError()
    {
        using var provider = await BuildProviderAsync();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var orm = services.GetRequiredService<QuickSqlOrm>();
        var manager = services.GetRequiredService<IAtriumUnitOfWorkManager>();
        await using var context = new FirstDocContext(orm, services);
        var failing = new ThrowingParticipant();

        await using (var unitOfWork = manager.Begin())
        {
            unitOfWork.Enlist(context);
            unitOfWork.Enlist(failing);
            context.Docs.Add(new TestDoc { Title = "should-not-survive" });

            await Assert.ThrowsAsync<InvalidOperationException>(() => unitOfWork.CommitAsync().AsTask());

            Assert.True(unitOfWork.IsCompleted);
            Assert.False(unitOfWork.IsCommitted);
            Assert.True(failing.RolledBack);
        }

        Assert.Empty(await ReadTitlesAsync(provider));
    }

    [Fact]
    public async Task Scope_HostsOnlyOneUnitOfWorkForItsLifetime()
    {
        using var provider = await BuildProviderAsync();
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IAtriumUnitOfWorkManager>();

        await using (var first = manager.Begin())
        {
            Assert.Throws<InvalidOperationException>(() => manager.Begin());
            await first.RollbackAsync();
        }

        // The ambient transaction slot is owned by the caller's flow, so a second unit of work must live
        // in a fresh scope rather than reusing this one after completion.
        Assert.Throws<InvalidOperationException>(() => manager.Begin());
    }

    [Fact]
    public async Task NonTransactionalUnitOfWork_CommitsEachParticipantDirectly()
    {
        using var provider = await BuildProviderAsync();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var orm = services.GetRequiredService<QuickSqlOrm>();
        var manager = services.GetRequiredService<IAtriumUnitOfWorkManager>();
        await using var context = new FirstDocContext(orm, services);

        await using (var unitOfWork = manager.Begin(new AtriumUnitOfWorkOptions { IsTransactional = false }))
        {
            Assert.False(unitOfWork.Options.IsTransactional);
            unitOfWork.Enlist(context);
            context.Docs.Add(new TestDoc { Title = "auto-committed" });
            await unitOfWork.CommitAsync();
        }

        Assert.Equal(["auto-committed"], await ReadTitlesAsync(provider));
    }

    [Fact]
    public async Task CancelledCommit_RollsBackAndReportsCancellation()
    {
        using var provider = await BuildProviderAsync();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var orm = services.GetRequiredService<QuickSqlOrm>();
        var manager = services.GetRequiredService<IAtriumUnitOfWorkManager>();
        await using var context = new FirstDocContext(orm, services);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await using (var unitOfWork = manager.Begin())
        {
            unitOfWork.Enlist(context);
            context.Docs.Add(new TestDoc { Title = "cancelled" });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => unitOfWork.CommitAsync(cancellation.Token).AsTask());
        }

        Assert.Empty(await ReadTitlesAsync(provider));
    }

    [Fact]
    public async Task Enlist_IsIdempotentAndRejectsParticipantsAfterCompletion()
    {
        using var provider = await BuildProviderAsync();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var orm = services.GetRequiredService<QuickSqlOrm>();
        var manager = services.GetRequiredService<IAtriumUnitOfWorkManager>();
        await using var first = new FirstDocContext(orm, services);
        await using var second = new SecondDocContext(orm, services);

        await using (var unitOfWork = manager.Begin())
        {
            unitOfWork.Enlist(first);
            unitOfWork.Enlist(first);
            await unitOfWork.RollbackAsync();

            Assert.Throws<InvalidOperationException>(() => unitOfWork.Enlist(second));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                unitOfWork.SaveChangesAsync(TestContext.Current.CancellationToken).AsTask());
        }
    }

    async Task<ServiceProvider> BuildProviderAsync()
    {
        var services = new ServiceCollection();
        services.AddAtriumApplication<UowHostModule>();
        services.AddSingleton<IQuickSqlSchemaContributor, TestDocSchemaContributor>();
        services.AddAtriumQuickSqlOrm(DbKind.Sqlite, $"Data Source={_database}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await AtriumQuickSqlSchema.SyncStructureAsync(provider);
        return provider;
    }

    static async Task<string[]> ReadTitlesAsync(ServiceProvider provider)
    {
        using var scope = provider.CreateScope();
        var orm = scope.ServiceProvider.GetRequiredService<QuickSqlOrm>();
        var rows = await orm.Select<TestDoc>().OrderBy(static row => row.Id).ToListAsync();
        return [.. rows.Select(static row => row.Title)];
    }

    sealed class FirstDocContext(QuickSqlOrm orm, IServiceProvider services) : AtriumDbContext(orm, services)
    {
        public DbSet<TestDoc> Docs => Set<TestDoc>();
    }

    sealed class SecondDocContext(QuickSqlOrm orm, IServiceProvider services) : AtriumDbContext(orm, services)
    {
        public DbSet<TestDoc> Docs => Set<TestDoc>();
    }

    [Fact]
    public async Task CommitWithoutPreCommitWorkSavesEachParticipantOnce()
    {
        // A second save pass exists to flush what pre-commit callbacks wrote. Running it unconditionally
        // would replay one-shot participants, such as an idempotency completion that checks its lease.
        using var provider = await BuildProviderAsync();
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IAtriumUnitOfWorkManager>();
        var participant = new CountingParticipant();

        await using (var unitOfWork = manager.Begin())
        {
            unitOfWork.Enlist(participant);
            await unitOfWork.CommitAsync();
        }

        Assert.Equal(1, participant.Saves);
    }

    [Fact]
    public async Task PreCommitWorkSavesParticipantsAgainSoItsWritesCommit()
    {
        using var provider = await BuildProviderAsync();
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IAtriumUnitOfWorkManager>();
        var participant = new CountingParticipant();

        await using (var unitOfWork = manager.Begin())
        {
            unitOfWork.Enlist(participant);
            unitOfWork.AddPreCommit(static _ => ValueTask.CompletedTask);
            await unitOfWork.CommitAsync();
        }

        Assert.Equal(2, participant.Saves);
    }

    sealed class CountingParticipant : IAtriumUnitOfWorkParticipant
    {
        public int Saves { get; private set; }

        public ValueTask SaveChangesAsync(CancellationToken cancellationToken)
        {
            Saves++;
            return ValueTask.CompletedTask;
        }

        public ValueTask RollbackAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    sealed class ThrowingParticipant : IAtriumUnitOfWorkParticipant
    {
        public bool RolledBack { get; private set; }

        public ValueTask SaveChangesAsync(CancellationToken cancellationToken)
            => ValueTask.FromException(new InvalidOperationException("simulated write failure"));

        public ValueTask RollbackAsync(CancellationToken cancellationToken)
        {
            RolledBack = true;
            return ValueTask.CompletedTask;
        }
    }

    [DependsOn(typeof(AtriumQuickSqlModule))]
    sealed class UowHostModule : AtriumModule;
}
