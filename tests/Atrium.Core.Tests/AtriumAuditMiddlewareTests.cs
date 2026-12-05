using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuickSql;
using QuickSql.Schema;
using Atrium.AspNetCore.AuditLogging;
using Atrium.AuditLogging;
using Atrium.Identity;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.QuickSql;
using Xunit;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace Atrium.Core.Tests;

/// <summary>
/// Runs <c>UseAtriumAuditLogging</c> against a live host, because only a real pipeline produces the fields
/// the row is supposed to carry: status, duration, response, and the endpoint-level exclusions.
/// </summary>
public sealed class AtriumAuditMiddlewareTests : IAsyncLifetime
{
    readonly List<(WebApplication Application, string Database)> _hosts = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var (application, _) in _hosts)
        {
            await application.StopAsync();
            await application.DisposeAsync();
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var (_, database) in _hosts)
        {
            if (File.Exists(database))
            {
                File.Delete(database);
            }
        }
    }

    [Fact]
    public async Task RequestRowCarriesStatusDurationAndCorrelation()
    {
        var (client, _) = await StartAsync();
        using var message = new HttpRequestMessage(HttpMethod.Post, "/audit/orders");
        message.Headers.Add("X-Correlation-Id", "corr-42");
        using var response = await client.SendAsync(message, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode);

        var entry = await SingleEntryAsync("/audit/orders");
        Assert.Equal("POST", entry.HttpMethod);
        Assert.Equal(200, entry.HttpStatusCode);
        Assert.Equal(AtriumAuditResult.Success, entry.Result);
        Assert.Equal("corr-42", entry.CorrelationId);
        Assert.True(entry.DurationMilliseconds >= 0);
        Assert.NotNull(entry.Application);
        Assert.NotNull(entry.MachineName);
    }

    [Fact]
    public async Task FailedRequestIsRecordedAsFailureWithError()
    {
        var (client, services) = await StartAsync();
        using var failure = await client.PostAsync("/audit/boom", null, TestContext.Current.CancellationToken);
        Assert.Equal(500, (int)failure.StatusCode);

        var entry = await SingleEntryAsync("/audit/boom");
        Assert.Equal(AtriumAuditResult.Failure, entry.Result);
        Assert.Equal(500, entry.HttpStatusCode);
        using var scope = services.CreateScope();
        var errors = await scope.ServiceProvider.GetRequiredService<IAtriumAuditLogQueryService>()
            .GetErrorsAsync(entry.Id, TestContext.Current.CancellationToken);
        var error = Assert.Single(errors);
        Assert.Equal("System.InvalidOperationException", error.ExceptionType);
        Assert.Contains("boom detail", error.Message, StringComparison.Ordinal);
        Assert.Null(error.StackTrace);
    }

    [Fact]
    public async Task SafeRequestsAreSkippedUnlessEnabled()
    {
        var (client, services) = await StartAsync();
        using var ok = await client.GetAsync("/audit/health", TestContext.Current.CancellationToken);
        Assert.True(ok.IsSuccessStatusCode);

        Assert.Empty(await EntriesAsync(services, "/audit/health"));

        var enabled = await StartAsync(static options => options.IsEnabledForSafeRequests = true);
        using var seen = await enabled.Client.GetAsync("/audit/health", TestContext.Current.CancellationToken);
        Assert.True(seen.IsSuccessStatusCode);
        Assert.NotEmpty(await EntriesAsync(enabled.Services, "/audit/health"));
    }

    [Fact]
    public async Task IgnoredUrlsAndDisabledEndpointsLeaveNothing()
    {
        var (client, services) = await StartAsync(static options => options.IgnoredUrlPrefixes.Add("/internal"));

        using var ignored = await client.PostAsync("/internal/ping", null, TestContext.Current.CancellationToken);
        Assert.True(ignored.IsSuccessStatusCode);
        using var quiet = await client.PostAsync("/audit/quiet", null, TestContext.Current.CancellationToken);
        Assert.True(quiet.IsSuccessStatusCode);

        Assert.Empty(await EntriesAsync(services, "/internal/ping"));
        Assert.Empty(await EntriesAsync(services, "/audit/quiet"));
    }

    [Fact]
    public async Task ActionRowIsNamedAfterTheServiceMethodBehindTheRoute()
    {
        var (client, services) = await StartAsync();
        using var response = await client.PostAsync("/audit/named", null, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode);

        // A URL is a poor thing to search an audit trail by: it moves when the route moves. The service method
        // the generator recorded is what an investigator looks for, and the contributor puts it on the root row
        // only because nobody labelled the operation.
        var entry = await SingleEntryAsync(services, "/audit/named");
        Assert.Contains(nameof(AtriumAuditMiddlewareTests), entry.Action, StringComparison.Ordinal);
        Assert.Contains(
            nameof(ActionRowIsNamedAfterTheServiceMethodBehindTheRoute),
            entry.Action,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALabeledActionSurvivesTheContributor()
    {
        var (client, services) = await StartAsync();
        using var response = await client.PostAsync("/audit/labelled", null, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode);

        // SetAction is a decision. A contributor fills a gap, it does not overrule one.
        var entry = await SingleEntryAsync(services, "/audit/labelled");
        Assert.Equal("orders.confirm", entry.Action);
    }

    [Fact]
    public async Task CapturedResponseKeepsMaskingRules()
    {
        var (client, services) = await StartAsync(static options => options.CaptureResponses = true);
        using var response = await client.PostAsync("/audit/orders", null, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode);

        var entry = await SingleEntryAsync(services, "/audit/orders");
        Assert.True(entry.ResponseCaptured);
        Assert.Contains("***", entry.ResponseBody, StringComparison.Ordinal);
        Assert.DoesNotContain("raw-token", entry.ResponseBody, StringComparison.Ordinal);
        Assert.Contains("\"id\":5", entry.ResponseBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExplicitSubmitInsideARequestDoesNotProduceASecondRow()
    {
        var (client, services) = await StartAsync();
        using var response = await client.PostAsync("/audit/refuse", null, TestContext.Current.CancellationToken);
        Assert.Equal(403, (int)response.StatusCode);

        // The application named its own outcome; the middleware must enrich that same row with the status
        // rather than append a second root row for the same request.
        var rows = await EntriesAsync(services, "/audit/refuse");
        var entry = Assert.Single(rows);
        Assert.Equal(403, entry.HttpStatusCode);
        Assert.Equal(AtriumAuditResult.Denied, entry.Result);
        Assert.Contains("not a member", entry.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OneRequestProducesOneRowThatCarriesItsChanges()
    {
        var (client, services) = await StartAsync();
        using var response = await client.PostAsync("/audit/users", null, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode);

        var entry = await SingleEntryAsync(services, "/audit/users");
        using var scope = services.CreateScope();
        var query = scope.ServiceProvider.GetRequiredService<IAtriumAuditLogQueryService>();

        // The write happened inside the request, so its column changes belong to the same audit row.
        Assert.Single(await EntriesAsync(services, "/audit/users"));
        Assert.Contains(
            await query.GetChangesAsync(entry.Id, TestContext.Current.CancellationToken),
            static change => change.EntityType == nameof(AtriumUser) && change.ChangeType == "inserted");
    }

    async Task<(HttpClient Client, IServiceProvider Services)> StartAsync(
        Action<AtriumAuditLoggingOptions>? configure = null)
    {
        var database = Path.Combine(Path.GetTempPath(), $"atrium-audit-http-{Guid.NewGuid():N}.db");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddAtriumApplication<AuditHttpModule>();
        builder.Services.Configure<AtriumIdentityOptions>(options => options.PasswordIterations = 1_000);
        builder.Services.Configure<AtriumMultiTenancyOptions>(options =>
            options.Tenants.Add(new TenantDefinition { Id = 1, Key = "acme", Name = "Acme" }));
        builder.Services.AddAtriumQuickSqlOrm(DbKind.Sqlite, $"Data Source={database}", schema =>
        {
            schema.SchemaSync = SchemaSyncPolicy.Execute;
            schema.ForceSchemaSync = true;
        });
        if (configure is not null)
        {
            builder.Services.Configure(configure);
        }

        var application = builder.Build();
        await AtriumQuickSqlSchema.SyncStructureAsync(application.Services);
        MapEndpoints(application);
        await application.StartAsync(TestContext.Current.CancellationToken);
        _hosts.Add((application, database));

        var address = application.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return (new HttpClient { BaseAddress = new Uri(address) }, application.Services);
    }

    static void MapEndpoints(WebApplication application)
    {
        application.UseRouting();
        application.UseAtriumAuditLogging();
        application.MapPost("/audit/orders", () => HttpResults.Json(new { id = 5, token = "raw-token" }));
        application.MapGet("/audit/health", () => HttpResults.Text("ok"));
        application.MapPost("/internal/ping", () => HttpResults.Text("pong"));
        application.MapPost("/audit/quiet", () => HttpResults.Text("quiet"))
            .WithMetadata(new DisableAtriumAuditingAttribute());
        application.MapPost("/audit/boom", BoomAsync);
        application.MapPost("/audit/users", (Func<HttpContext, Task<IResult>>)CreateUserAsync);
        application.MapPost("/audit/refuse", async (HttpContext context) =>
        {
            // A refusal path that records its own outcome, exactly as the audit contract tells callers to do.
            var audit = context.RequestServices.GetRequiredService<IAtriumAuditLogWriter>();
            audit.SetAction("orders.refund");
            await audit.SubmitAsync(AtriumAuditResult.Denied, "The subject is not a member of the tenant.");
            return HttpResults.StatusCode(403);
        });

        // A generated endpoint carries the service and method behind its route, which the audit contributor
        // turns into the action name. These two stand in for one: metadata present, and metadata plus a label
        // the application chose itself.
        application.MapPost("/audit/named", () => HttpResults.Text("named"))
            .WithMetadata(new Atrium.AspNetCore.HttpApi.AtriumApplicationServiceMetadata(
                typeof(AtriumAuditMiddlewareTests),
                nameof(ActionRowIsNamedAfterTheServiceMethodBehindTheRoute)));

        application.MapPost("/audit/labelled", (Func<HttpContext, Task<IResult>>)LabelledAsync)
            .WithMetadata(new Atrium.AspNetCore.HttpApi.AtriumApplicationServiceMetadata(
                typeof(AtriumAuditMiddlewareTests),
                "IgnoredBecauseAlreadyLabelled"));
    }

    static async Task<IResult> LabelledAsync(HttpContext context)
    {
        context.RequestServices.GetRequiredService<IAtriumAuditLogWriter>().SetAction("orders.confirm");
        await Task.Yield();
        return HttpResults.Text("labelled");
    }

    // A throwing lambda cannot convert to RequestDelegate, so the failure is returned as a faulted task.
    static Task BoomAsync(HttpContext context) => Task.FromException(new InvalidOperationException("boom detail"));

    static async Task<IResult> CreateUserAsync(HttpContext context)
    {
        var users = context.RequestServices.GetRequiredService<IAtriumUserManager>();
        var created = await users.CreateAsync(
            "http-ada",
            "Password1234",
            cancellationToken: context.RequestAborted);
        return created.IsSuccess ? HttpResults.Ok() : HttpResults.StatusCode(500);
    }

    async Task<AtriumAuditLogRecord> SingleEntryAsync(string url)
        => await SingleEntryAsync(_hosts[^1].Application.Services, url);

    static async Task<AtriumAuditLogRecord> SingleEntryAsync(IServiceProvider services, string url)
        => Assert.Single(await EntriesAsync(services, url));

    static async Task<IReadOnlyList<AtriumAuditLogRecord>> EntriesAsync(IServiceProvider services, string url)
    {
        // Audit rows commit with the request's unit of work, so another scope can lag the response the
        // client already received. Waiting also makes an "absent" assertion mean something.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (true)
        {
            var matched = (await RowsAsync(services)).Where(record => record.Url == url).ToList();
            if (matched.Count > 0 || DateTime.UtcNow >= deadline)
            {
                return matched;
            }

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    static async Task<IReadOnlyList<AtriumAuditLogRecord>> RowsAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var query = scope.ServiceProvider.GetRequiredService<IAtriumAuditLogQueryService>();
        var all = await query.FindAsync(new AtriumAuditLogQuery(Take: 50), TestContext.Current.CancellationToken);
        return all;
    }
}

[DependsOn(typeof(AtriumAuditLoggingModule), typeof(AtriumIdentityModule), typeof(AtriumMultiTenancyModule))]
sealed class AuditHttpModule : AtriumModule;
