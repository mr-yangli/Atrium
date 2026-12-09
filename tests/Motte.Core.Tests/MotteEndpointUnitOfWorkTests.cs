using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuickSql;
using QuickSql.Schema;
using Motte.AspNetCore;
using Motte.AspNetCore.Http;
using Motte.AspNetCore.HttpApi;
using Motte.Idempotency.QuickSql;
using Motte.Identity;
using Motte.Modularity;
using Motte.MultiTenancy;
using Motte.QuickSql;
using Motte.Uow;
using Xunit;

namespace Motte.Core.Tests;

/// <summary>
/// Runs generated application service endpoints against a live host, because the claim under test is that a
/// service becomes transactional by convention: the boundary is opened by the pipeline rather than by the
/// method, and what a refusal leaves behind is the difference between a lockout that holds and one an
/// attacker can reset by failing on purpose.
/// </summary>
public sealed class MotteEndpointUnitOfWorkTests : IAsyncLifetime
{
    WebApplication _application = null!;
    string _database = null!;
    HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _database = Path.Combine(Path.GetTempPath(), $"motte-endpoint-uow-{Guid.NewGuid():N}.db");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddMotteApplication<EndpointUowHostModule>();
        builder.Services.Configure<MotteIdentityOptions>(options => options.PasswordIterations = 1_000);
        builder.Services.AddMotteQuickSqlOrm(DbKind.Sqlite, $"Data Source={_database}", static schema =>
        {
            schema.SchemaSync = SchemaSyncPolicy.Execute;
            schema.ForceSchemaSync = true;
        });
        builder.Services.AddScoped<IEndpointProbeApplicationService, EndpointProbeApplicationService>();

        _application = builder.Build();
        await MotteQuickSqlSchema.SyncStructureAsync(_application.Services);
        _application.UseMotteIdempotency();
        _application.UseMotteExceptionHandler();
        _application.MapMotteCoreTestsApplicationEndpoints();
        await _application.StartAsync(TestContext.Current.CancellationToken);

        var address = _application.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        _client = new HttpClient { BaseAddress = new Uri(address) };
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _application.StopAsync();
        await _application.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_database))
        {
            File.Delete(_database);
        }
    }

    [Fact]
    public async Task GeneratedWriteEndpointRunsInsideATransactionalBoundary()
    {
        var echo = await PostAsync("/api/endpoint-uow/commit?name=committed");

        Assert.True(echo.HasBoundary, echo.ToString());
        Assert.True(echo.IsTransactional);
        Assert.True(await UserExistsAsync("committed"), "a committed endpoint must leave its row readable from another scope.");
    }

    [Fact]
    public async Task GeneratedReadEndpointGetsABoundaryWithoutATransaction()
    {
        var echo = await GetAsync("/api/endpoint-uow/boundary");

        // A query should not hold a connection in a transaction for the length of a request, but it still
        // runs inside the boundary, so a method that turns out to write is covered by it.
        Assert.True(echo.HasBoundary, echo.ToString());
        Assert.False(echo.IsTransactional);
    }

    [Fact]
    public async Task UnexpectedFailureRollsTheEndpointBack()
    {
        // The witness row is committed first so the absence below is a statement about the rollback and not
        // about a scope that simply cannot see committed work.
        await PostAsync("/api/endpoint-uow/commit?name=witness");
        var fault = await _client.PostAsync("/api/endpoint-uow/fault?name=rolled-back", null);

        Assert.Equal(System.Net.HttpStatusCode.InternalServerError, fault.StatusCode);
        Assert.True(await UserExistsAsync("witness"));
        Assert.False(await UserExistsAsync("rolled-back"));
    }

    [Fact]
    public async Task RefusalKeepsWhatItRecordedBeforeRefusing()
    {
        // The failed-attempt counter case: a refused request whose record disappears is a refusal an
        // attacker can undo by trying again.
        var refusal = await _client.PostAsync("/api/endpoint-uow/refuse?name=refused", null);

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, refusal.StatusCode);
        Assert.True(await UserExistsAsync("refused"));
    }

    [Fact]
    public async Task UnexpectedFailureStillRollsBackOnARejectionEndpoint()
    {
        // CommitOnRejection covers the client errors the application chose, not a fault nobody chose.
        var fault = await _client.PostAsync("/api/endpoint-uow/refuse-fault?name=refused-fault", null);

        Assert.Equal(System.Net.HttpStatusCode.InternalServerError, fault.StatusCode);
        Assert.False(await UserExistsAsync("refused-fault"));
    }

    [Fact]
    public async Task RefusalInsideTheIdempotencyBoundaryKeepsItsRecord()
    {
        // The middleware opened the unit of work, not the endpoint filter, so the rejection rule has to be
        // the same one. Otherwise the record a refused idempotent request wrote is rolled back by whichever
        // component happened to be in charge.
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/endpoint-uow/idempotent-refuse?name=idempotent-refused");
        request.Headers.Add("Idempotency-Key", "probe-refusal-1");
        using var refusal = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, refusal.StatusCode);
        Assert.True(await UserExistsAsync("idempotent-refused"));
    }

    [Fact]
    public async Task FaultInsideTheIdempotencyBoundaryRollsBackAndFreesTheKey()
    {
        // Storing a fault as the replayable answer would do two things at once: commit the write the
        // endpoint made before it broke, and strand the caller on a replayed 5xx for the whole retention
        // period. Neither is what a non-CommitOnRejection endpoint asked for.
        using var first = new HttpRequestMessage(
            HttpMethod.Post, "/api/endpoint-uow/idempotent-fault?name=idem-faulted&fault=true");
        first.Headers.Add("Idempotency-Key", "probe-fault-1");
        using var faulted = await _client.SendAsync(first, TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.InternalServerError, faulted.StatusCode);
        Assert.False(
            await UserExistsAsync("idem-faulted"),
            "a faulted idempotent request must not leave its write behind");

        // Same key, different request. A claim that was kept — as a completed error or as an in-progress
        // lease — answers this with 409; only a released key lets the caller try again.
        using var retry = new HttpRequestMessage(
            HttpMethod.Post, "/api/endpoint-uow/idempotent-fault?name=idem-retried&fault=false");
        retry.Headers.Add("Idempotency-Key", "probe-fault-1");
        using var second = await _client.SendAsync(retry, TestContext.Current.CancellationToken);

        var echo = await ReadEchoAsync(second);
        Assert.True(echo.HasBoundary, echo.ToString());
        Assert.True(await UserExistsAsync("idem-retried"));
    }

    [Fact]
    public async Task DeclaredUnitOfWorkOptionsReachTheIdempotencyBoundary()
    {
        // The middleware owns this boundary, so it has to read the same metadata the endpoint filter would.
        // Otherwise [MotteUnitOfWork] on an idempotent endpoint is a declaration that changes nothing.
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/endpoint-uow/idempotent-loose");
        request.Headers.Add("Idempotency-Key", "probe-loose-1");
        using var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        var echo = await ReadEchoAsync(response);
        Assert.True(echo.HasBoundary, echo.ToString());
        Assert.False(echo.IsTransactional, echo.ToString());
    }

    [Fact]
    public async Task DeclaredIsolationReachesTheBoundaryThroughGeneratedMetadata()
    {
        var echo = await PostAsync("/api/endpoint-uow/declared");

        // Four steps had to hold: the enum as an attribute argument, the generator writing it out, the
        // endpoint metadata carrying it, and the filter mapping it onto the boundary. SQLite is asked for
        // the level it honors, because this pins the plumbing rather than the server's capability.
        Assert.True(echo.HasBoundary, echo.ToString());
        Assert.True(echo.IsTransactional);
        Assert.Equal(nameof(System.Data.IsolationLevel.Unspecified), echo.IsolationLevel);
    }

    [Fact]
    public void GeneratedMetadata_KeepsEveryDeclaredUnitOfWorkOption()
    {
        var declared = from dataSource in ((IEndpointRouteBuilder)_application).DataSources
                       from endpoint in dataSource.Endpoints.OfType<RouteEndpoint>()
                       let attribute = endpoint.Metadata.GetMetadata<MotteUnitOfWorkAttribute>()
                       where attribute is not null
                       select (Path: endpoint.RoutePattern.RawText!, attribute);
        var byRoute = declared.ToDictionary(static row => row.Path, static row => row.attribute, StringComparer.Ordinal);

        // The service's own choice, and the interface it was declared on, both have to arrive.
        Assert.True(byRoute["/api/endpoint-uow/refuse"].CommitOnRejection);
        Assert.True(byRoute["/api/endpoint-uow/unwrapped"].IsDisabled);
        Assert.Equal(MotteUnitOfWorkTransaction.Disabled, byRoute["/api/endpoint-uow/loose"].Transaction);
        Assert.Equal(MotteUnitOfWorkIsolation.Default, byRoute["/api/endpoint-uow/declared"].Isolation);
        Assert.Equal(MotteUnitOfWorkTransaction.Inherited, byRoute["/api/endpoint-uow/refuse"].Transaction);

        // Declared once on the interface, seen on a method that names nothing itself.
        var inherited = byRoute["/api/endpoint-uow/inherited"];
        Assert.Equal(MotteUnitOfWorkIsolation.Snapshot, inherited.Isolation);
        Assert.Equal(MotteUnitOfWorkTransaction.Disabled, inherited.Transaction);

        // The audit row is named after the service method, which only the generator knows.
        var service = (from dataSource in ((IEndpointRouteBuilder)_application).DataSources
                       from endpoint in dataSource.Endpoints.OfType<RouteEndpoint>()
                       where endpoint.RoutePattern.RawText == "/api/endpoint-uow/commit"
                       select endpoint.Metadata.GetMetadata<MotteApplicationServiceMetadata>()).Single();
        Assert.Equal(nameof(IEndpointProbeApplicationService), service.ServiceType.Name);
        Assert.Equal(nameof(IEndpointProbeApplicationService.CommitAsync), service.MethodName);
    }

    [Fact]
    public async Task DeclaredNonTransactionalOverridesTheWriteConvention()
    {
        var echo = await PostAsync("/api/endpoint-uow/loose");

        Assert.True(echo.HasBoundary, echo.ToString());
        Assert.False(echo.IsTransactional);
    }

    [Fact]
    public async Task DisabledAttributeLeavesTheEndpointWithoutABoundary()
    {
        var echo = await PostAsync("/api/endpoint-uow/unwrapped");

        Assert.False(echo.HasBoundary);
    }

    async Task<EndpointBoundaryEcho> PostAsync(string path)
    {
        using var response = await _client.PostAsync(path, null, TestContext.Current.CancellationToken);
        return await ReadEchoAsync(response);
    }

    async Task<EndpointBoundaryEcho> GetAsync(string path)
    {
        using var response = await _client.GetAsync(path, TestContext.Current.CancellationToken);
        return await ReadEchoAsync(response);
    }

    static async Task<EndpointBoundaryEcho> ReadEchoAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {body}");

        // Every generated response arrives inside the framework envelope, so the payload is the data member.
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("data").Deserialize<EndpointBoundaryEcho>(
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    async Task<bool> UserExistsAsync(string name)
    {
        using var scope = _application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IMotteUserManager>();
        return await users.FindByNameAsync(name, TestContext.Current.CancellationToken) is not null;
    }
}

[DependsOn(
    typeof(MotteAspNetCoreModule),
    typeof(MotteIdentityModule),
    typeof(MotteMultiTenancyModule),
    typeof(MotteIdempotencyQuickSqlModule),
    typeof(MotteQuickSqlModule))]
sealed class EndpointUowHostModule : MotteModule;

/// <summary>
/// The surface used to observe the conventional boundary. One route per declared attribute shape, because
/// the shape is what the test is about.
/// </summary>
public interface IEndpointProbeApplicationService : IApplicationService
{
    /// <summary>Writes and reports the boundary the convention gave a write.</summary>
    [MotteRoute("POST", "/api/endpoint-uow/commit")]
    Task<EndpointBoundaryEcho> CommitAsync([FromQuery] string name, CancellationToken cancellationToken);

    /// <summary>Reports the boundary a read gets.</summary>
    [MotteRoute("GET", "/api/endpoint-uow/boundary")]
    Task<EndpointBoundaryEcho> BoundaryAsync(CancellationToken cancellationToken);

    /// <summary>Writes, then fails with an unexpected error.</summary>
    [MotteRoute("POST", "/api/endpoint-uow/fault")]
    Task<EndpointBoundaryEcho> FaultAsync([FromQuery] string name, CancellationToken cancellationToken);

    /// <summary>Writes, then refuses the request on purpose, and says the record must survive.</summary>
    [MotteRoute("POST", "/api/endpoint-uow/refuse")]
    [MotteUnitOfWork(CommitOnRejection = true)]
    Task<EndpointBoundaryEcho> RefuseAsync([FromQuery] string name, CancellationToken cancellationToken);

    /// <summary>Writes, then fails unexpectedly on an endpoint that asked to keep refusals.</summary>
    [MotteRoute("POST", "/api/endpoint-uow/refuse-fault")]
    [MotteUnitOfWork(CommitOnRejection = true)]
    Task<EndpointBoundaryEcho> RefuseButFaultAsync([FromQuery] string name, CancellationToken cancellationToken);

    /// <summary>Reports the boundary a method that declares itself transactional gets.</summary>
    [MotteRoute("POST", "/api/endpoint-uow/declared")]
    [MotteUnitOfWork(Transaction = MotteUnitOfWorkTransaction.Enabled)]
    Task<EndpointBoundaryEcho> DeclaredAsync(CancellationToken cancellationToken);

    /// <summary>Reports the boundary a write gets when it declares itself non-transactional.</summary>
    [MotteRoute("POST", "/api/endpoint-uow/loose")]
    [MotteUnitOfWork(Transaction = MotteUnitOfWorkTransaction.Disabled)]
    Task<EndpointBoundaryEcho> LooseAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Writes, then refuses, behind the idempotency middleware: that middleware owns the boundary, and a
    /// refusal must still keep what the endpoint recorded before it.
    /// </summary>
    [MotteRoute("POST", "/api/endpoint-uow/idempotent-refuse")]
    [MotteIdempotent]
    [MotteUnitOfWork(CommitOnRejection = true)]
    Task<EndpointBoundaryEcho> IdempotentRefuseAsync([FromQuery] string name, CancellationToken cancellationToken);

    /// <summary>Reports whether any boundary exists for an endpoint that opted out of the convention.</summary>
    [MotteRoute("POST", "/api/endpoint-uow/unwrapped")]
    [MotteUnitOfWork(IsDisabled = true)]
    Task<EndpointBoundaryEcho> UnwrappedAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Writes, then faults, behind the idempotency middleware. The exception handler sits inside that
    /// middleware, so what reaches it is the 5xx envelope the handler wrote rather than an exception.
    /// </summary>
    [MotteRoute("POST", "/api/endpoint-uow/idempotent-fault")]
    [MotteIdempotent]
    Task<EndpointBoundaryEcho> IdempotentFaultAsync(
        [FromQuery] string name,
        [FromQuery] bool fault,
        CancellationToken cancellationToken);

    /// <summary>An idempotent write that declares its own transaction choice.</summary>
    [MotteRoute("POST", "/api/endpoint-uow/idempotent-loose")]
    [MotteIdempotent]
    [MotteUnitOfWork(Transaction = MotteUnitOfWorkTransaction.Disabled)]
    Task<EndpointBoundaryEcho> IdempotentLooseAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Declares its unit of work once for the whole contract, the way <c>IMotteAuthApplicationService</c> does,
/// so the interface-level fallback has a route of its own to be read from. Never invoked: an implementation
/// would need a store, and nothing here is about what the method does.
/// </summary>
[MotteUnitOfWork(
    Transaction = MotteUnitOfWorkTransaction.Disabled,
    Isolation = MotteUnitOfWorkIsolation.Snapshot)]
public interface IInheritedProbeApplicationService : IApplicationService
{
    /// <summary>Names nothing itself and must inherit the contract's choice.</summary>
    [MotteRoute("GET", "/api/endpoint-uow/inherited")]
    Task<EndpointBoundaryEcho> EchoAsync(CancellationToken cancellationToken);
}

/// <summary>What the endpoint saw about its own unit of work.</summary>
/// <param name="HasBoundary">Whether a boundary was open while the method ran.</param>
/// <param name="IsTransactional">Whether that boundary was transactional.</param>
/// <param name="IsolationLevel">The isolation level it was opened with, or <see langword="null"/>.</param>
public sealed record EndpointBoundaryEcho(bool HasBoundary, bool IsTransactional, string? IsolationLevel);

public sealed class EndpointProbeApplicationService(
    IMotteUserManager users,
    IMotteUnitOfWorkManager unitOfWork) : IEndpointProbeApplicationService
{
    /// <inheritdoc />
    public async Task<EndpointBoundaryEcho> CommitAsync(string name, CancellationToken cancellationToken)
    {
        await CreateAsync(name, cancellationToken);
        return Echo();
    }

    /// <inheritdoc />
    public Task<EndpointBoundaryEcho> BoundaryAsync(CancellationToken cancellationToken) => Task.FromResult(Echo());

    /// <inheritdoc />
    public async Task<EndpointBoundaryEcho> FaultAsync(string name, CancellationToken cancellationToken)
    {
        await CreateAsync(name, cancellationToken);
        throw new InvalidOperationException("the probe failed after writing");
    }

    /// <inheritdoc />
    public async Task<EndpointBoundaryEcho> RefuseAsync(string name, CancellationToken cancellationToken)
    {
        await CreateAsync(name, cancellationToken);
        throw new MotteHttpException(400, "Probe.Refused", "The probe refused after writing.");
    }

    /// <inheritdoc />
    public async Task<EndpointBoundaryEcho> RefuseButFaultAsync(string name, CancellationToken cancellationToken)
    {
        await CreateAsync(name, cancellationToken);
        throw new InvalidOperationException("the probe failed after writing on a rejection endpoint");
    }

    /// <inheritdoc />
    public Task<EndpointBoundaryEcho> DeclaredAsync(CancellationToken cancellationToken) => Task.FromResult(Echo());

    /// <inheritdoc />
    public Task<EndpointBoundaryEcho> LooseAsync(CancellationToken cancellationToken) => Task.FromResult(Echo());

    /// <inheritdoc />
    public async Task<EndpointBoundaryEcho> IdempotentRefuseAsync(
        string name,
        CancellationToken cancellationToken)
    {
        await CreateAsync(name, cancellationToken);
        throw new MotteHttpException(400, "Probe.Refused", "The probe refused inside an idempotent boundary.");
    }

    /// <inheritdoc />
    public Task<EndpointBoundaryEcho> UnwrappedAsync(CancellationToken cancellationToken) => Task.FromResult(Echo());

    /// <inheritdoc />
    public async Task<EndpointBoundaryEcho> IdempotentFaultAsync(
        string name,
        bool fault,
        CancellationToken cancellationToken)
    {
        await CreateAsync(name, cancellationToken);
        if (fault)
        {
            throw new InvalidOperationException("the probe faulted inside an idempotent boundary");
        }

        return Echo();
    }

    /// <inheritdoc />
    public Task<EndpointBoundaryEcho> IdempotentLooseAsync(CancellationToken cancellationToken) => Task.FromResult(Echo());

    async Task CreateAsync(string name, CancellationToken cancellationToken)
    {
        var created = await users.CreateAsync(name, "Password1234", cancellationToken: cancellationToken);
        if (!created.IsSuccess)
        {
            throw new InvalidOperationException($"the probe could not create its user: {created.Error?.Code}");
        }
    }

    EndpointBoundaryEcho Echo()
    {
        var current = unitOfWork.Current;
        return new EndpointBoundaryEcho(
            current is not null,
            current?.Options.IsTransactional ?? false,
            current?.Options.IsolationLevel.ToString());
    }
}
