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
using Atrium.AspNetCore;
using Atrium.AspNetCore.Http;
using Atrium.AspNetCore.HttpApi;
using Atrium.Idempotency.QuickSql;
using Atrium.Identity;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.QuickSql;
using Atrium.Uow;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Runs generated application service endpoints against a live host, because the claim under test is that a
/// service becomes transactional by convention: the boundary is opened by the pipeline rather than by the
/// method, and what a refusal leaves behind is the difference between a lockout that holds and one an
/// attacker can reset by failing on purpose.
/// </summary>
public sealed class AtriumEndpointUnitOfWorkTests : IAsyncLifetime
{
    WebApplication _application = null!;
    string _database = null!;
    HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _database = Path.Combine(Path.GetTempPath(), $"atrium-endpoint-uow-{Guid.NewGuid():N}.db");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddAtriumApplication<EndpointUowHostModule>();
        builder.Services.Configure<AtriumIdentityOptions>(options => options.PasswordIterations = 1_000);
        builder.Services.AddAtriumQuickSqlOrm(DbKind.Sqlite, $"Data Source={_database}", static schema =>
        {
            schema.SchemaSync = SchemaSyncPolicy.Execute;
            schema.ForceSchemaSync = true;
        });
        builder.Services.AddScoped<IEndpointProbeApplicationService, EndpointProbeApplicationService>();

        _application = builder.Build();
        await AtriumQuickSqlSchema.SyncStructureAsync(_application.Services);
        _application.UseAtriumIdempotency();
        _application.UseAtriumExceptionHandler();
        _application.MapAtriumCoreTestsApplicationEndpoints();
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
                       let attribute = endpoint.Metadata.GetMetadata<AtriumUnitOfWorkAttribute>()
                       where attribute is not null
                       select (Path: endpoint.RoutePattern.RawText!, attribute);
        var byRoute = declared.ToDictionary(static row => row.Path, static row => row.attribute, StringComparer.Ordinal);

        // The service's own choice, and the interface it was declared on, both have to arrive.
        Assert.True(byRoute["/api/endpoint-uow/refuse"].CommitOnRejection);
        Assert.True(byRoute["/api/endpoint-uow/unwrapped"].IsDisabled);
        Assert.Equal(AtriumUnitOfWorkTransaction.Disabled, byRoute["/api/endpoint-uow/loose"].Transaction);
        Assert.Equal(AtriumUnitOfWorkIsolation.Default, byRoute["/api/endpoint-uow/declared"].Isolation);
        Assert.Equal(AtriumUnitOfWorkTransaction.Inherited, byRoute["/api/endpoint-uow/refuse"].Transaction);

        // Declared once on the interface, seen on a method that names nothing itself.
        var inherited = byRoute["/api/endpoint-uow/inherited"];
        Assert.Equal(AtriumUnitOfWorkIsolation.Snapshot, inherited.Isolation);
        Assert.Equal(AtriumUnitOfWorkTransaction.Disabled, inherited.Transaction);

        // The audit row is named after the service method, which only the generator knows.
        var service = (from dataSource in ((IEndpointRouteBuilder)_application).DataSources
                       from endpoint in dataSource.Endpoints.OfType<RouteEndpoint>()
                       where endpoint.RoutePattern.RawText == "/api/endpoint-uow/commit"
                       select endpoint.Metadata.GetMetadata<AtriumApplicationServiceMetadata>()).Single();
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
        var users = scope.ServiceProvider.GetRequiredService<IAtriumUserManager>();
        return await users.FindByNameAsync(name, TestContext.Current.CancellationToken) is not null;
    }
}

[DependsOn(
    typeof(AtriumAspNetCoreModule),
    typeof(AtriumIdentityModule),
    typeof(AtriumMultiTenancyModule),
    typeof(AtriumIdempotencyQuickSqlModule),
    typeof(AtriumQuickSqlModule))]
sealed class EndpointUowHostModule : AtriumModule;

/// <summary>
/// The surface used to observe the conventional boundary. One route per declared attribute shape, because
/// the shape is what the test is about.
/// </summary>
public interface IEndpointProbeApplicationService : IApplicationService
{
    /// <summary>Writes and reports the boundary the convention gave a write.</summary>
    [AtriumRoute("POST", "/api/endpoint-uow/commit")]
    Task<EndpointBoundaryEcho> CommitAsync([FromQuery] string name, CancellationToken cancellationToken);

    /// <summary>Reports the boundary a read gets.</summary>
    [AtriumRoute("GET", "/api/endpoint-uow/boundary")]
    Task<EndpointBoundaryEcho> BoundaryAsync(CancellationToken cancellationToken);

    /// <summary>Writes, then fails with an unexpected error.</summary>
    [AtriumRoute("POST", "/api/endpoint-uow/fault")]
    Task<EndpointBoundaryEcho> FaultAsync([FromQuery] string name, CancellationToken cancellationToken);

    /// <summary>Writes, then refuses the request on purpose, and says the record must survive.</summary>
    [AtriumRoute("POST", "/api/endpoint-uow/refuse")]
    [AtriumUnitOfWork(CommitOnRejection = true)]
    Task<EndpointBoundaryEcho> RefuseAsync([FromQuery] string name, CancellationToken cancellationToken);

    /// <summary>Writes, then fails unexpectedly on an endpoint that asked to keep refusals.</summary>
    [AtriumRoute("POST", "/api/endpoint-uow/refuse-fault")]
    [AtriumUnitOfWork(CommitOnRejection = true)]
    Task<EndpointBoundaryEcho> RefuseButFaultAsync([FromQuery] string name, CancellationToken cancellationToken);

    /// <summary>Reports the boundary a method that declares itself transactional gets.</summary>
    [AtriumRoute("POST", "/api/endpoint-uow/declared")]
    [AtriumUnitOfWork(Transaction = AtriumUnitOfWorkTransaction.Enabled)]
    Task<EndpointBoundaryEcho> DeclaredAsync(CancellationToken cancellationToken);

    /// <summary>Reports the boundary a write gets when it declares itself non-transactional.</summary>
    [AtriumRoute("POST", "/api/endpoint-uow/loose")]
    [AtriumUnitOfWork(Transaction = AtriumUnitOfWorkTransaction.Disabled)]
    Task<EndpointBoundaryEcho> LooseAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Writes, then refuses, behind the idempotency middleware: that middleware owns the boundary, and a
    /// refusal must still keep what the endpoint recorded before it.
    /// </summary>
    [AtriumRoute("POST", "/api/endpoint-uow/idempotent-refuse")]
    [AtriumIdempotent]
    [AtriumUnitOfWork(CommitOnRejection = true)]
    Task<EndpointBoundaryEcho> IdempotentRefuseAsync([FromQuery] string name, CancellationToken cancellationToken);

    /// <summary>Reports whether any boundary exists for an endpoint that opted out of the convention.</summary>
    [AtriumRoute("POST", "/api/endpoint-uow/unwrapped")]
    [AtriumUnitOfWork(IsDisabled = true)]
    Task<EndpointBoundaryEcho> UnwrappedAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Declares its unit of work once for the whole contract, the way <c>IAtriumAuthApplicationService</c> does,
/// so the interface-level fallback has a route of its own to be read from. Never invoked: an implementation
/// would need a store, and nothing here is about what the method does.
/// </summary>
[AtriumUnitOfWork(
    Transaction = AtriumUnitOfWorkTransaction.Disabled,
    Isolation = AtriumUnitOfWorkIsolation.Snapshot)]
public interface IInheritedProbeApplicationService : IApplicationService
{
    /// <summary>Names nothing itself and must inherit the contract's choice.</summary>
    [AtriumRoute("GET", "/api/endpoint-uow/inherited")]
    Task<EndpointBoundaryEcho> EchoAsync(CancellationToken cancellationToken);
}

/// <summary>What the endpoint saw about its own unit of work.</summary>
/// <param name="HasBoundary">Whether a boundary was open while the method ran.</param>
/// <param name="IsTransactional">Whether that boundary was transactional.</param>
/// <param name="IsolationLevel">The isolation level it was opened with, or <see langword="null"/>.</param>
public sealed record EndpointBoundaryEcho(bool HasBoundary, bool IsTransactional, string? IsolationLevel);

public sealed class EndpointProbeApplicationService(
    IAtriumUserManager users,
    IAtriumUnitOfWorkManager unitOfWork) : IEndpointProbeApplicationService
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
        throw new AtriumHttpException(400, "Probe.Refused", "The probe refused after writing.");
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
        throw new AtriumHttpException(400, "Probe.Refused", "The probe refused inside an idempotent boundary.");
    }

    /// <inheritdoc />
    public Task<EndpointBoundaryEcho> UnwrappedAsync(CancellationToken cancellationToken) => Task.FromResult(Echo());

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
