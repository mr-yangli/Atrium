using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuickSql;
using QuickSql.Schema;
using Spark.EventBus;
using Spark.Modularity;
using Spark.QuickSql;
using Spark.Uow;
using Xunit;

namespace Spark.Core.Tests;

/// <summary>
/// Proves domain event dispatch against a live database, because the claims that matter — the handler's
/// writes landing in the same transaction, and post-commit work not running after a rollback — cannot be
/// observed without a real transaction.
/// </summary>
public sealed class SparkEventBusTests : IDisposable
{
    readonly string _database = Path.Combine(Path.GetTempPath(), $"spark-events-{Guid.NewGuid():N}.db");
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
            var manager = scope.ServiceProvider.GetRequiredService<ISparkUnitOfWorkManager>();
            var bus = scope.ServiceProvider.GetRequiredService<ISparkEventBus>();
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
            var manager = scope.ServiceProvider.GetRequiredService<ISparkUnitOfWorkManager>();
            var bus = scope.ServiceProvider.GetRequiredService<ISparkEventBus>();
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
        var manager = scope.ServiceProvider.GetRequiredService<ISparkUnitOfWorkManager>();
        var bus = scope.ServiceProvider.GetRequiredService<ISparkEventBus>();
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
        var manager = scope.ServiceProvider.GetRequiredService<ISparkUnitOfWorkManager>();
        var bus = scope.ServiceProvider.GetRequiredService<ISparkEventBus>();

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
        var manager = scope.ServiceProvider.GetRequiredService<ISparkUnitOfWorkManager>();
        var bus = scope.ServiceProvider.GetRequiredService<ISparkEventBus>();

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
            var manager = scope.ServiceProvider.GetRequiredService<ISparkUnitOfWorkManager>();
            var bus = scope.ServiceProvider.GetRequiredService<ISparkEventBus>();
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
        var manager = scope.ServiceProvider.GetRequiredService<ISparkUnitOfWorkManager>();
        var bus = scope.ServiceProvider.GetRequiredService<ISparkEventBus>();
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
        var manager = scope.ServiceProvider.GetRequiredService<ISparkUnitOfWorkManager>();
        var bus = scope.ServiceProvider.GetRequiredService<ISparkEventBus>();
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
        await scope.ServiceProvider.GetRequiredService<ISparkEventBus>().PublishAsync(new OrderCreatedEvent("inline"));

        Assert.Equal(["handled:inline"], journal.Entries.Take(1).ToArray());
    }

    [Fact]
    public async Task UnknownEventWithoutHandlersIsIgnored()
    {
        using var provider = await BuildProviderAsync();

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<ISparkEventBus>();
        await bus.PublishAsync(new OrphanEvent());
        await bus.PublishAfterCommitAsync(new OrphanEvent());
    }

    async Task<ServiceProvider> BuildProviderAsync()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddLogging(builder => builder.AddProvider(_logs));
        services.AddSingleton<Journal>();
        services.AddSparkApplication<EventHostModule>();
        services.Configure<SparkQuickSqlOptions>(options => options.ApplyTenantFilters = false);
        services.AddSingleton<IQuickSqlSchemaContributor, TestDocSchemaContributor>();
        services.AddScoped<TestDataDbContext>();
        services.AddSparkQuickSqlOrm(DbKind.Sqlite, $"Data Source={_database}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });
        services.AddSparkDomainEventHandler<OrderCreatedEvent, OrderHandler>();
        services.AddSparkDomainEventHandler<OrderCreatedEvent, OrderAuditHandler>();
        services.AddSparkDomainEventHandler<PaymentEvent, PaymentFirstHandler>();
        services.AddSparkDomainEventHandler<PaymentEvent, PaymentSecondHandler>();
        services.AddSparkDomainEventHandler<SeenEvent, SeenHandler>();
        services.AddSparkDomainEventHandler<PoisonEvent, PoisonHandler>();
        services.AddSparkDomainEventHandler<PoisonAfterCommitEvent, PoisonAfterCommitHandler>();

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await SparkQuickSqlSchema.SyncStructureAsync(provider);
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

    record OrderCreatedEvent(string OrderId) : ISparkDomainEvent;

    record PaymentEvent : ISparkDomainEvent;

    record SeenEvent(string Title) : ISparkDomainEvent;

    record PoisonEvent : ISparkDomainEvent;

    record PoisonAfterCommitEvent : ISparkDomainEvent;

    record OrphanEvent : ISparkDomainEvent;

    sealed class OrderHandler(Journal journal, ISparkEventBus bus) : ISparkDomainEventHandler<OrderCreatedEvent>
    {
        public ValueTask HandleAsync(OrderCreatedEvent eventData, CancellationToken cancellationToken)
        {
            journal.Add($"handled:{eventData.OrderId}");

            // A handler publishing during the same phase appends behind the current batch.
            return bus.PublishAfterCommitAsync(new SeenEvent(eventData.OrderId), cancellationToken);
        }
    }

    sealed class OrderAuditHandler(Journal journal, TestDataDbContext context) : ISparkDomainEventHandler<OrderCreatedEvent>
    {
        public async ValueTask HandleAsync(OrderCreatedEvent eventData, CancellationToken cancellationToken)
        {
            journal.Add($"audit:{eventData.OrderId}");
            context.Docs.Add(new TestDoc { Title = $"audit:{eventData.OrderId}" });
            await Task.CompletedTask;
        }
    }

    sealed class PaymentFirstHandler(Journal journal) : ISparkDomainEventHandler<PaymentEvent>
    {
        public ValueTask HandleAsync(PaymentEvent eventData, CancellationToken cancellationToken)
        {
            journal.Add("payment:first");
            return ValueTask.CompletedTask;
        }
    }

    sealed class PaymentSecondHandler(Journal journal) : ISparkDomainEventHandler<PaymentEvent>
    {
        public ValueTask HandleAsync(PaymentEvent eventData, CancellationToken cancellationToken)
        {
            journal.Add("payment:second");
            return ValueTask.CompletedTask;
        }
    }

    sealed class SeenHandler(Journal journal, TestDataDbContext context) : ISparkDomainEventHandler<SeenEvent>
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

    sealed class PoisonHandler : ISparkDomainEventHandler<PoisonEvent>
    {
        public ValueTask HandleAsync(PoisonEvent eventData, CancellationToken cancellationToken)
            => throw new InvalidOperationException("handler failed");
    }

    sealed class PoisonAfterCommitHandler : ISparkDomainEventHandler<PoisonAfterCommitEvent>
    {
        public ValueTask HandleAsync(PoisonAfterCommitEvent eventData, CancellationToken cancellationToken)
            => throw new InvalidOperationException("post-commit handler failed");
    }

    [DependsOn(typeof(SparkQuickSqlModule), typeof(SparkEventBusModule))]
    sealed class EventHostModule : SparkModule;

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
