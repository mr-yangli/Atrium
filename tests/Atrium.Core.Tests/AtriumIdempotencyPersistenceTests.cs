using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Schema;
using Atrium.AspNetCore;
using Atrium.AspNetCore.HttpApi;
using Atrium.AspNetCore.Idempotency;
using Atrium.Idempotency;
using Atrium.Idempotency.QuickSql;
using Atrium.Modularity;
using Atrium.QuickSql;
using Atrium.Uow;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Proves that a completed idempotency record is committed in the same QuickSql transaction as the
/// business writes it guards, including through the real HTTP middleware.
/// </summary>
public sealed class AtriumIdempotencyPersistenceTests : IDisposable
{
    readonly string _database = Path.Combine(Path.GetTempPath(), $"atrium-idem-{Guid.NewGuid():N}.db");
    readonly string _httpDatabase = Path.Combine(Path.GetTempPath(), $"atrium-idem-http-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var path in new[] { _database, _httpDatabase })
        {
            for (var attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }

                    break;
                }
                catch (IOException)
                {
                    Thread.Sleep(50);
                }
            }
        }
    }

    [Fact]
    public async Task TryAcquire_ReplaysCompletedResponseAndConflictsOnADifferentRequest()
    {
        using var provider = await BuildProviderAsync(_database);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IAtriumIdempotencyStore>();
        const string body = "{\"name\":\"first\"}";
        var expires = DateTimeOffset.UtcNow.AddMinutes(5);

        var acquired = await store.TryAcquireAsync("tenant:1", "create", "key-1", Fingerprint(body), expires, default);
        Assert.Equal(AtriumIdempotencyAcquisitionStatus.Acquired, acquired.Status);

        await store.CompleteAsync(
            "tenant:1", "create", "key-1", acquired.LeaseId!, CreateResponse(body), expires, default);

        var replay = await store.TryAcquireAsync("tenant:1", "create", "key-1", Fingerprint(body), expires, default);
        Assert.Equal(AtriumIdempotencyAcquisitionStatus.Replay, replay.Status);
        Assert.Equal(body, Encoding.UTF8.GetString(replay.Response!.Body.Span));

        var conflict = await store.TryAcquireAsync(
            "tenant:1", "create", "key-1", Fingerprint("{\"name\":\"other\"}"), expires, default);
        Assert.Equal(AtriumIdempotencyAcquisitionStatus.Conflict, conflict.Status);
    }

    [Fact]
    public async Task TryAcquire_ReportsInProgressUntilTheKeyIsCompleted()
    {
        using var provider = await BuildProviderAsync(_database);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IAtriumIdempotencyStore>();
        var expires = DateTimeOffset.UtcNow.AddMinutes(5);
        var fingerprint = Fingerprint("body");

        var acquired = await store.TryAcquireAsync("tenant:1", "create", "key-2", fingerprint, expires, default);
        Assert.Equal(AtriumIdempotencyAcquisitionStatus.Acquired, acquired.Status);

        var again = await store.TryAcquireAsync("tenant:1", "create", "key-2", fingerprint, expires, default);
        Assert.Equal(AtriumIdempotencyAcquisitionStatus.InProgress, again.Status);
        Assert.NotNull(again.RetryAfter);
    }


    [Fact]
    public async Task ReleaseFreesTheKeyForImmediateRetry()
    {
        using var provider = await BuildProviderAsync(_database);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IAtriumIdempotencyStore>();
        var expires = DateTimeOffset.UtcNow.AddMinutes(5);
        var fingerprint = Fingerprint("released");

        var acquired = await store.TryAcquireAsync("tenant:1", "create", "key-7", fingerprint, expires, default);
        Assert.Equal(AtriumIdempotencyAcquisitionStatus.Acquired, acquired.Status);

        // A failed attempt leaves nothing replayable, so holding the key for the whole lease punishes the
        // caller for a failure the provider itself observed.
        await store.ReleaseAsync("tenant:1", "create", "key-7", acquired.LeaseId!, default);

        var retried = await store.TryAcquireAsync("tenant:1", "create", "key-7", fingerprint, expires, default);
        Assert.Equal(AtriumIdempotencyAcquisitionStatus.Acquired, retried.Status);

        // A stale release must not disturb the claim that is now current.
        await store.ReleaseAsync("tenant:1", "create", "key-7", acquired.LeaseId!, default);
        var stillHeld = await store.TryAcquireAsync("tenant:1", "create", "key-7", fingerprint, expires, default);
        Assert.Equal(AtriumIdempotencyAcquisitionStatus.InProgress, stillHeld.Status);
    }
    [Fact]
    public async Task Commit_CompletesTheKeyTogetherWithTheBusinessWrite()
    {
        using var provider = await BuildProviderAsync(_database);
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var orm = services.GetRequiredService<QuickSqlOrm>();
        var manager = services.GetRequiredService<IAtriumUnitOfWorkManager>();
        var store = services.GetRequiredService<IAtriumIdempotencyStore>();
        await using var context = new TestDataDbContext(orm, services);
        var expires = DateTimeOffset.UtcNow.AddMinutes(5);
        var fingerprint = Fingerprint("committed");
        var acquired = await store.TryAcquireAsync("tenant:1", "create", "key-3", fingerprint, expires, default);

        await using (var unitOfWork = manager.Begin())
        {
            unitOfWork.Enlist(context);
            context.Docs.Add(new TestDoc { Title = "business-row" });
            await store.CompleteAsync(
                "tenant:1", "create", "key-3", acquired.LeaseId!, CreateResponse("committed"), expires, default);
            await unitOfWork.CommitAsync();
        }

        // A completed unit of work closes its session connection; verification uses a fresh scope.
        using var verifyScope = provider.CreateScope();
        var replay = await verifyScope.ServiceProvider.GetRequiredService<IAtriumIdempotencyStore>()
            .TryAcquireAsync("tenant:1", "create", "key-3", fingerprint, expires, default);
        Assert.Equal(AtriumIdempotencyAcquisitionStatus.Replay, replay.Status);
        Assert.Equal(["business-row"], await ReadTitlesAsync(provider));
    }

    [Fact]
    public async Task PreCommitWorkDoesNotReplayTheCompletionParticipant()
    {
        using var provider = await BuildProviderAsync(_database);
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var orm = services.GetRequiredService<QuickSqlOrm>();
        var manager = services.GetRequiredService<IAtriumUnitOfWorkManager>();
        var store = services.GetRequiredService<IAtriumIdempotencyStore>();
        await using var context = new TestDataDbContext(orm, services);
        var expires = DateTimeOffset.UtcNow.AddMinutes(5);
        var fingerprint = Fingerprint("pre-commit");
        var acquired = await store.TryAcquireAsync("tenant:1", "create", "key-9", fingerprint, expires, default);

        await using (var unitOfWork = manager.Begin())
        {
            unitOfWork.Enlist(context);
            context.Docs.Add(new TestDoc { Title = "with-event" });
            await store.CompleteAsync(
                "tenant:1", "create", "key-9", acquired.LeaseId!, CreateResponse("pre-commit"), expires, default);

            // A before-commit callback (which is what a domain event publish installs) makes the unit of
            // work save its participants a second time. The completion update is one-shot: replaying it
            // finds the row already Completed, reports zero affected rows, and used to roll back a business
            // write that was perfectly fine while leaving the key claimed.
            unitOfWork.AddPreCommit(static _ => ValueTask.CompletedTask);
            await unitOfWork.CommitAsync();
        }

        using var verifyScope = provider.CreateScope();
        var replay = await verifyScope.ServiceProvider.GetRequiredService<IAtriumIdempotencyStore>()
            .TryAcquireAsync("tenant:1", "create", "key-9", fingerprint, expires, default);
        Assert.Equal(AtriumIdempotencyAcquisitionStatus.Replay, replay.Status);
        Assert.Equal(["with-event"], await ReadTitlesAsync(provider));
    }

    [Fact]
    public async Task Rollback_KeepsBothTheBusinessWriteAndTheCompletionUncommitted()
    {
        using var provider = await BuildProviderAsync(_database);
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var orm = services.GetRequiredService<QuickSqlOrm>();
        var manager = services.GetRequiredService<IAtriumUnitOfWorkManager>();
        var store = services.GetRequiredService<IAtriumIdempotencyStore>();
        await using var context = new TestDataDbContext(orm, services);
        var expires = DateTimeOffset.UtcNow.AddMinutes(5);
        var fingerprint = Fingerprint("rolled-back");
        var acquired = await store.TryAcquireAsync("tenant:1", "create", "key-4", fingerprint, expires, default);

        await using (var unitOfWork = manager.Begin())
        {
            unitOfWork.Enlist(context);
            context.Docs.Add(new TestDoc { Title = "never-committed" });
            await store.CompleteAsync(
                "tenant:1", "create", "key-4", acquired.LeaseId!, CreateResponse("rolled-back"), expires, default);
            await unitOfWork.RollbackAsync();
        }

        using var verifyScope = provider.CreateScope();
        Assert.Empty(await ReadTitlesAsync(provider));
        // A failed operation leaves the key in progress rather than silently allowing a replay.
        var retry = await verifyScope.ServiceProvider.GetRequiredService<IAtriumIdempotencyStore>()
            .TryAcquireAsync("tenant:1", "create", "key-4", fingerprint, expires, default);
        Assert.Equal(AtriumIdempotencyAcquisitionStatus.InProgress, retry.Status);
    }

    [Fact]
    public async Task Middleware_CommitsBusinessAndCompletionInOneTransaction()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAtriumApplication<IdempotencyWebHostModule>();
        builder.Services.AddSingleton<IQuickSqlSchemaContributor, TestDocSchemaContributor>();
        builder.Services.AddAtriumIdempotency();
        builder.Services.AddSingleton<IAtriumIdempotencyPartitionResolver, FixedPartitionResolver>();
        builder.Services.AddAtriumQuickSqlOrm(DbKind.Sqlite, $"Data Source={_httpDatabase}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });

        var application = builder.Build();
        await AtriumQuickSqlSchema.SyncStructureAsync(application.Services);
        application.UseRouting();
        application.UseAtriumIdempotency();
        application.MapPost("/api/idempotent-uow", static async context =>
        {
            var services = context.RequestServices;
            var orm = services.GetRequiredService<QuickSqlOrm>();
            var manager = services.GetRequiredService<IAtriumUnitOfWorkManager>();
            var unitOfWork = manager.Current
                ?? throw new InvalidOperationException("The idempotency middleware must open the unit of work.");
            await using var dbContext = new TestDataDbContext(orm, services);
            unitOfWork.Enlist(dbContext);
            dbContext.Docs.Add(new TestDoc { Title = "http-row" });
            await context.Response.WriteAsync("done");
        }).WithMetadata(new AtriumIdempotentAttribute());
        await application.StartAsync();

        try
        {
            var address = application.Services.GetRequiredService<
                Microsoft.AspNetCore.Hosting.Server.IServer>().Features
                .Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient { BaseAddress = new Uri(address) };

            using var first = await SendAsync(client, "http-key", "payload");
            Assert.True(first.IsSuccessStatusCode);
            Assert.Equal("done", await first.Content.ReadAsStringAsync());

            // Same key and fingerprint replays the stored response; the endpoint must not run again.
            using var replay = await SendAsync(client, "http-key", "payload");
            Assert.True(replay.IsSuccessStatusCode);
            Assert.Equal("done", await replay.Content.ReadAsStringAsync());

            using var provider = await BuildProviderAsync(_httpDatabase);
            Assert.Equal(["http-row"], await ReadTitlesAsync(provider));
        }
        finally
        {
            await application.StopAsync();
            await application.DisposeAsync();
        }
    }

    static Task<HttpResponseMessage> SendAsync(HttpClient client, string key, string body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/idempotent-uow")
        {
            Content = new StringContent(body, Encoding.UTF8, "text/plain")
        };
        request.Headers.Add(AtriumIdempotencyOptions.HeaderName, key);
        return client.SendAsync(request);
    }

    static AtriumIdempotencyResponse CreateResponse(string body)
        => new(
            StatusCodes.Status200OK,
            "text/plain",
            Encoding.UTF8.GetBytes(body),
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase));

    static byte[] Fingerprint(string body) => SHA256.HashData(Encoding.UTF8.GetBytes(body));

    static async Task<string[]> ReadTitlesAsync(ServiceProvider provider)
    {
        using var scope = provider.CreateScope();
        var orm = scope.ServiceProvider.GetRequiredService<QuickSqlOrm>();
        var rows = await orm.Select<TestDoc>().OrderBy(static row => row.Id).ToListAsync();
        return [.. rows.Select(static row => row.Title)];
    }

    static async Task<ServiceProvider> BuildProviderAsync(string database)
    {
        var services = new ServiceCollection();
        services.AddAtriumApplication<IdempotencyHostModule>();
        services.AddSingleton<IQuickSqlSchemaContributor, TestDocSchemaContributor>();
        services.AddAtriumQuickSqlOrm(DbKind.Sqlite, $"Data Source={database}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await AtriumQuickSqlSchema.SyncStructureAsync(provider);
        return provider;
    }

    sealed class FixedPartitionResolver : IAtriumIdempotencyPartitionResolver
    {
        public ValueTask<string> ResolvePartitionAsync(HttpContext httpContext, CancellationToken cancellationToken)
            => ValueTask.FromResult("test-partition");
    }

    [DependsOn(typeof(AtriumIdempotencyQuickSqlModule))]
    sealed class IdempotencyHostModule : AtriumModule;

    [DependsOn(typeof(AtriumIdempotencyQuickSqlModule), typeof(AtriumAspNetCoreModule))]
    sealed class IdempotencyWebHostModule : AtriumModule;
}
