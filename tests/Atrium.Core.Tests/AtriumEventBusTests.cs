using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuickSql;
using QuickSql.Schema;
using Atrium.EventBus;
using Atrium.Modularity;
using Atrium.QuickSql;
using Atrium.Uow;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Proves domain event dispatch against a live database, because the claims that matter — the handler's
/// writes landing in the same transaction, and post-commit work not running after a rollback — cannot be
/// observed without a real transaction.
/// </summary>
public sealed class AtriumEventBusTests : IDisposable
{
    readonly string _database = Path.Combine(Path.GetTempPath(), $"atrium-events-{Guid.NewGuid():N}.db");
    readonly CollectingLoggerProvider _logs = new();

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_database))
        {
            File.Delete(_database);
        }
    }

    [Fact]
    public async Task PreCommitHandlerWritesJoinTheOriginatingTransaction()
    {
        using var provider = await BuildProviderAsync();
        var journal = provider.GetRequiredService<Journal>();

        using (var scope = provider.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<IAtriumUnitOfWorkManager>();
            var bus = scope.ServiceProvider.GetRequiredService<IAtriumEventBus>();
            var context = scope.ServiceProvider.GetRequiredService<TestDataDbContext>();

            await using (var unitOfWork = manager.Begin())
            {
                unitOfWork.Enlist(context);
                context.Docs.Add(new TestDoc { Title = "order" });
                await bus.PublishAsync(new OrderCreatedEvent("order"));
                await unitOfWork.CommitAsync();
            }
        }

        // The post-commit handler read the audit row back, so the handler write committed with the unit of
        // work rather than in a transaction of its own.
        Assert.Equal(["handled:order", "audit:order", "seen:order:committed"], journal.Entries);

        using var check = provider.CreateScope();
        var rows = await ReadTitlesAsync(check.ServiceProvider);
        Assert.Contains("audit:order", rows);
    }

    [Fact]
    public async Task RollbackSuppressesPreCommitHandlersEntirely()
    {
        using var provider = await BuildProviderAsync();
        var journal = provider.GetRequiredService<Journal>();

        using (var scope = provider.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<IAtriumUnitOfWorkManager>();
            var bus = scope.ServiceProvider.GetRequiredService<IAtriumEventBus>();
            var context = scope.ServiceProvider.GetRequiredService<TestDataDbContext>();

            await using (var unitOfWork = manager.Begin())
            {
                unitOfWork.Enlist(context);
                context.Docs.Add(new TestDoc { Title = "order" });
                await bus.PublishAsync(new OrderCreatedEvent("order"));
                await unitOfWork.RollbackAsync();
            }
        }

        Assert.Empty(journal.Entries);
        using var check = provider.CreateScope();
        Assert.Empty(await ReadTitlesAsync(check.ServiceProvider));
    }

    [Fact]
    public async Task HandlerFailureAbortsTheCommit()
    {
        using var provider = await BuildProviderAsync();

        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IAtriumUnitOfWorkManager>();
        var bus = scope.ServiceProvider.GetRequiredService<IAtriumEventBus>();
        var context = scope.ServiceProvider.GetRequiredService<TestDataDbContext>();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var unitOfWork = manager.Begin();
            unitOfWork.Enlist(context);
            context.Docs.Add(new TestDoc { Title = "order" });
            await bus.PublishAsync(new PoisonEvent());
            await unitOfWork.CommitAsync();
        });

        // Nothing persisted: the aggregate write and the handler side effects share the failed transaction.
        using var check = provider.CreateScope();
        Assert.Empty(await ReadTitlesAsync(check.ServiceProvider));
    }

    [Fact]
    public async Task EventsAndNestedEvents_DeliverBreadthFirst()
    {
        using var provider = await BuildProviderAsync();
        var journal = provider.GetRequiredService<Journal>();

        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IAtriumUnitOfWorkManager>();
        var bus = scope.ServiceProvider.GetRequiredService<IAtriumEventBus>();

        await using (var unitOfWork = manager.Begin())
        {
            await bus.PublishAsync(new OrderCreatedEvent("A"));
            await bus.PublishAsync(new OrderCreatedEvent("B"));
            await unitOfWork.CommitAsync();
        }

        // Each event runs its own handlers before the next event is dequeued, and the nested after-commit
        // events only run once the transaction committed.
        Assert.Equal(["handled:A", "audit:A", "handled:B", "audit:B"], journal.Entries.Take(4).ToArray());
        Assert.Equal(["seen:A:missing", "seen:B:missing"], journal.Entries.Skip(4).ToArray());
    }

    [Fact]
    public async Task MultipleHandlers_RunInRegistrationOrder()
    {
        using var provider = await BuildProviderAsync();
        var journal = provider.GetRequiredService<Journal>();

        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IAtriumUnitOfWorkManager>();
        var bus = scope.ServiceProvider.GetRequiredService<IAtriumEventBus>();

        await using (var unitOfWork = manager.Begin())
        {
            await bus.PublishAsync(new PaymentEvent());
            await unitOfWork.CommitAsync();
        }

        Assert.Equal(["payment:first", "payment:second"], journal.Entries);
    }

    [Fact]
    public async Task AfterCommitHandlersRunOnlyOnceDataIsDurable()
    {
        using var provider = await BuildProviderAsync();
        var journal = provider.GetRequiredService<Journal>();

        using (var scope = provider.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<IAtriumUnitOfWorkManager>();
            var bus = scope.ServiceProvider.GetRequiredService<IAtriumEventBus>();
            var context = scope.ServiceProvider.GetRequiredService<TestDataDbContext>();

            await using (var unitOfWork = manager.Begin())
            {
                unitOfWork.Enlist(context);
                context.Docs.Add(new TestDoc { Title = "notice" });
                await bus.PublishAfterCommitAsync(new SeenEvent("notice"));
                Assert.Empty(journal.Entries);
                await unitOfWork.CommitAsync();
            }
        }

        // The handler read its own row back, which only works after the commit landed.
        Assert.Equal(["seen:notice:committed"], journal.Entries);
    }

    [Fact]
    public async Task AfterCommitHandlersDoNotRunAfterRollback()
    {
        using var provider = await BuildProviderAsync();
        var journal = provider.GetRequiredService<Journal>();

        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IAtriumUnitOfWorkManager>();
        var bus = scope.ServiceProvider.GetRequiredService<IAtriumEventBus>();
        var context = scope.ServiceProvider.GetRequiredService<TestDataDbContext>();

        await using (var unitOfWork = manager.Begin())
        {
            unitOfWork.Enlist(context);
            context.Docs.Add(new TestDoc { Title = "notice" });
            await bus.PublishAfterCommitAsync(new SeenEvent("notice"));
            await unitOfWork.RollbackAsync();
        }

        Assert.Empty(journal.Entries);
    }

    [Fact]
    public async Task AfterCommitFailureIsReportedWithoutUndoingTheCommit()
    {
        using var provider = await BuildProviderAsync();

        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IAtriumUnitOfWorkManager>();
        var bus = scope.ServiceProvider.GetRequiredService<IAtriumEventBus>();
        var context = scope.ServiceProvider.GetRequiredService<TestDataDbContext>();

        bool committed;
        await using (var unitOfWork = manager.Begin())
        {
            unitOfWork.Enlist(context);
            context.Docs.Add(new TestDoc { Title = "kept" });
            await bus.PublishAfterCommitAsync(new PoisonAfterCommitEvent());
            await unitOfWork.CommitAsync();
            committed = unitOfWork.IsCommitted;
        }

        Assert.True(committed);
        using var check = provider.CreateScope();
        Assert.Contains("kept", await ReadTitlesAsync(check.ServiceProvider));
        Assert.Contains(_logs.Messages, static message => message.Contains("post-commit", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WithoutAUnitOfWorkPublishesDispatchImmediately()
    {
        using var provider = await BuildProviderAsync();
        var journal = provider.GetRequiredService<Journal>();

        using var scope = provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IAtriumEventBus>().PublishAsync(new OrderCreatedEvent("inline"));

        Assert.Equal(["handled:inline"], journal.Entries.Take(1).ToArray());
    }

    [Fact]
    public async Task UnknownEventWithoutHandlersIsIgnored()
    {
        using var provider = await BuildProviderAsync();

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IAtriumEventBus>();
        await bus.PublishAsync(new OrphanEvent());
        await bus.PublishAfterCommitAsync(new OrphanEvent());
    }

    async Task<ServiceProvider> BuildProviderAsync()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddLogging(builder => builder.AddProvider(_logs));
        services.AddSingleton<Journal>();
        services.AddAtriumApplication<EventHostModule>();
        services.Configure<AtriumQuickSqlOptions>(options => options.ApplyTenantFilters = false);
        services.AddSingleton<IQuickSqlSchemaContributor, TestDocSchemaContributor>();
        services.AddScoped<TestDataDbContext>();
        services.AddAtriumQuickSqlOrm(DbKind.Sqlite, $"Data Source={_database}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });
        services.AddAtriumDomainEventHandler<OrderCreatedEvent, OrderHandler>();
        services.AddAtriumDomainEventHandler<OrderCreatedEvent, OrderAuditHandler>();
        services.AddAtriumDomainEventHandler<PaymentEvent, PaymentFirstHandler>();
        services.AddAtriumDomainEventHandler<PaymentEvent, PaymentSecondHandler>();
        services.AddAtriumDomainEventHandler<SeenEvent, SeenHandler>();
        services.AddAtriumDomainEventHandler<PoisonEvent, PoisonHandler>();
        services.AddAtriumDomainEventHandler<PoisonAfterCommitEvent, PoisonAfterCommitHandler>();

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await AtriumQuickSqlSchema.SyncStructureAsync(provider);
        return provider;
    }

    static async Task<string[]> ReadTitlesAsync(IServiceProvider services)
    {
        var orm = services.GetRequiredService<QuickSqlOrm>();
        var rows = await orm.Select<TestDoc>().OrderBy(static row => row.Title).ToListAsync();
        return [.. rows.Select(static row => row.Title)];
    }

    sealed class Journal
    {
        readonly List<string> _entries = [];

        public IReadOnlyList<string> Entries
        {
            get
            {
                lock (_entries)
                {
                    return [.. _entries];
                }
            }
        }

        internal void Add(string entry)
        {
            lock (_entries)
            {
                _entries.Add(entry);
            }
        }
    }

    record OrderCreatedEvent(string OrderId) : IAtriumDomainEvent;

    record PaymentEvent : IAtriumDomainEvent;

    record SeenEvent(string Title) : IAtriumDomainEvent;

    record PoisonEvent : IAtriumDomainEvent;

    record PoisonAfterCommitEvent : IAtriumDomainEvent;

    record OrphanEvent : IAtriumDomainEvent;

    sealed class OrderHandler(Journal journal, IAtriumEventBus bus) : IAtriumDomainEventHandler<OrderCreatedEvent>
    {
        public ValueTask HandleAsync(OrderCreatedEvent eventData, CancellationToken cancellationToken)
        {
            journal.Add($"handled:{eventData.OrderId}");

            // A handler publishing during the same phase appends behind the current batch.
            return bus.PublishAfterCommitAsync(new SeenEvent(eventData.OrderId), cancellationToken);
        }
    }

    sealed class OrderAuditHandler(Journal journal, TestDataDbContext context) : IAtriumDomainEventHandler<OrderCreatedEvent>
    {
        public async ValueTask HandleAsync(OrderCreatedEvent eventData, CancellationToken cancellationToken)
        {
            journal.Add($"audit:{eventData.OrderId}");
            context.Docs.Add(new TestDoc { Title = $"audit:{eventData.OrderId}" });
            await Task.CompletedTask;
        }
    }

    sealed class PaymentFirstHandler(Journal journal) : IAtriumDomainEventHandler<PaymentEvent>
    {
        public ValueTask HandleAsync(PaymentEvent eventData, CancellationToken cancellationToken)
        {
            journal.Add("payment:first");
            return ValueTask.CompletedTask;
        }
    }

    sealed class PaymentSecondHandler(Journal journal) : IAtriumDomainEventHandler<PaymentEvent>
    {
        public ValueTask HandleAsync(PaymentEvent eventData, CancellationToken cancellationToken)
        {
            journal.Add("payment:second");
            return ValueTask.CompletedTask;
        }
    }

    sealed class SeenHandler(Journal journal, TestDataDbContext context) : IAtriumDomainEventHandler<SeenEvent>
    {
        public async ValueTask HandleAsync(SeenEvent eventData, CancellationToken cancellationToken)
        {
            // Reading the row back is only possible when the write is already durable.
            var title = eventData.Title;
            var rows = await context.Docs
                .Where(row => row.Title == title)
                .ToListAsync(cancellationToken);
            journal.Add($"seen:{eventData.Title}:{(rows.Count > 0 ? "committed" : "missing")}");
        }
    }

    sealed class PoisonHandler : IAtriumDomainEventHandler<PoisonEvent>
    {
        public ValueTask HandleAsync(PoisonEvent eventData, CancellationToken cancellationToken)
            => throw new InvalidOperationException("handler failed");
    }

    sealed class PoisonAfterCommitHandler : IAtriumDomainEventHandler<PoisonAfterCommitEvent>
    {
        public ValueTask HandleAsync(PoisonAfterCommitEvent eventData, CancellationToken cancellationToken)
            => throw new InvalidOperationException("post-commit handler failed");
    }

    [DependsOn(typeof(AtriumQuickSqlModule), typeof(AtriumEventBusModule))]
    sealed class EventHostModule : AtriumModule;

    sealed class CollectingLoggerProvider : ILoggerProvider
    {
        readonly System.Collections.Concurrent.ConcurrentBag<string> _messages = [];

        public IReadOnlyCollection<string> Messages => _messages;

        public ILogger CreateLogger(string categoryName) => new Collector(_messages);

        public void Dispose()
        {
        }

        sealed class Collector(System.Collections.Concurrent.ConcurrentBag<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
                => messages.Add($"{logLevel}:{formatter(state, exception)}");
        }
    }
}
