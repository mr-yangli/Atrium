using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Atrium.AspNetCore.Http;
using Atrium.AspNetCore.HttpApi;
using Atrium.AspNetCore;
using Atrium.Results;
using Atrium.Validation.DependencyInjection;
using Xunit;

namespace Atrium.Core.Tests;

public sealed class AtriumDynamicApiTests
{
    [Fact]
    public async Task GeneratedEndpoint_BindsRouteAndQueryAndPreservesAuthorizationMetadata()
    {
        await using var application = await StartApplicationAsync();

        var endpoint = Assert.Single(
            ((IEndpointRouteBuilder)application).DataSources
                .SelectMany(static dataSource => dataSource.Endpoints)
                .OfType<RouteEndpoint>(),
            static endpoint => endpoint.RoutePattern.RawText == "/api/users/{id}");

        var authorizedEndpoint = Assert.Single(
            ((IEndpointRouteBuilder)application).DataSources
                .SelectMany(static dataSource => dataSource.Endpoints)
                .OfType<RouteEndpoint>(),
            static endpoint => endpoint.RoutePattern.RawText == "/api/admin/users");
        Assert.Contains(
            authorizedEndpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(),
            static authorization => authorization.Policy == "users.read");

        using var client = CreateClient(application);
        using var response = await client.GetAsync("/api/users/42?details=true&count=7");
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var root = document.RootElement;
        Assert.True(root.GetProperty("success").GetBoolean());
        Assert.Equal(42, root.GetProperty("data").GetProperty("id").GetInt32());
        Assert.True(root.GetProperty("data").GetProperty("includeDetails").GetBoolean());
        Assert.Equal(7, root.GetProperty("data").GetProperty("count").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("traceId").GetString()));

        using var defaultResponse = await client.GetAsync("/api/users/42?details=false");
        using var defaultDocument = await JsonDocument.ParseAsync(await defaultResponse.Content.ReadAsStreamAsync());
        Assert.Equal(2, defaultDocument.RootElement.GetProperty("data").GetProperty("count").GetInt32());

        using var failedResponse = await client.GetAsync("/api/users/missing");
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, failedResponse.StatusCode);
        using var failedDocument = await JsonDocument.ParseAsync(await failedResponse.Content.ReadAsStreamAsync());
        Assert.Equal("Users.NotFound", failedDocument.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task GeneratedEndpoint_EnforcesAnnotationsDeclaredOnAScalarParameter()
    {
        await using var application = await StartApplicationAsync();
        using var client = CreateClient(application);

        using var accepted = await client.GetAsync("/api/users/ranged?skip=5");
        Assert.Equal(System.Net.HttpStatusCode.OK, accepted.StatusCode);

        // Validator reflects the properties of the value's type, and an int has none: a [Range] on a query
        // parameter used to be a guarantee that no code kept.
        using var refused = await client.GetAsync("/api/users/ranged?skip=500");
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, refused.StatusCode);
        using var document = await JsonDocument.ParseAsync(await refused.Content.ReadAsStreamAsync());
        Assert.Equal("ValidationFailed", document.RootElement.GetProperty("code").GetString());
        Assert.Contains(
            document.RootElement.GetProperty("data").EnumerateArray().ToArray(),
            static member => member.ToString().Contains("skip", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GeneratedEndpoint_MapsRoutesDeclaredOnABaseContract()
    {
        await using var application = await StartApplicationAsync();
        using var client = CreateClient(application);

        using var response = await client.GetAsync("/api/crud/9");
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal(
            "from-base-contract",
            document.RootElement.GetProperty("data").GetProperty("name").GetString());
    }

    [Fact]
    public async Task GeneratedEndpoint_BindsRequestBody()
    {
        await using var application = await StartApplicationAsync();
        using var client = CreateClient(application);
        using var response = await client.PostAsync(
            "/api/users",
            new StringContent(
                """{"name":"Ada","address":{"city":"London"}}""",
                Encoding.UTF8,
                "application/json"));

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal("Ada", document.RootElement.GetProperty("data").GetProperty("name").GetString());

        using var invalidResponse = await client.PostAsync(
            "/api/users",
            new StringContent(
                """{"name":"","address":{"city":""}}""",
                Encoding.UTF8,
                "application/json"));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, invalidResponse.StatusCode);
        using var invalidDocument = await JsonDocument.ParseAsync(await invalidResponse.Content.ReadAsStreamAsync());
        var invalidRoot = invalidDocument.RootElement;
        Assert.Equal("ValidationFailed", invalidRoot.GetProperty("code").GetString());
        var errors = invalidRoot.GetProperty("data").EnumerateArray().ToArray();
        Assert.Contains(errors, static error => error.GetProperty("memberName").GetString() == "Name");
        Assert.Contains(errors, static error => error.GetProperty("memberName").GetString() == "Address.City");
    }

    private static async Task<WebApplication> StartApplicationAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAtriumValidation();
        builder.Services.AddExceptionHandler<AtriumExceptionHandler>();
        builder.Services.AddSingleton<IUserApplicationService, TestUserApplicationService>();
        builder.Services.AddSingleton<ICrudApplicationService, TestCrudApplicationService>();
        var application = builder.Build();
        application.UseAtriumExceptionHandler();
        application.MapAtriumCoreTestsApplicationEndpoints();
        await application.StartAsync();
        return application;
    }

    private static HttpClient CreateClient(WebApplication application)
    {
        var server = application.Services.GetRequiredService<IServer>();
        var address = server.Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return new HttpClient { BaseAddress = new Uri(address) };
    }
}

public interface IUserApplicationService : IApplicationService
{
    [AtriumRoute("GET", "/api/users/{id}")]
    Task<DynamicUserResponse> GetAsync(
        [FromRoute(Name = "id")] int userId,
        [FromQuery(Name = "details")] bool includeDetails,
        CancellationToken cancellationToken,
        [FromQuery] int count = 2);

    [Authorize(Policy = "users.read")]
    [AtriumRoute("GET", "/api/admin/users")]
    Task GetAdminReportAsync(CancellationToken cancellationToken);

    [AtriumRoute("POST", "/api/users")]
    Task<DynamicUserResponse> CreateAsync(
        [FromBody] DynamicCreateUserRequest request,
        CancellationToken cancellationToken);

    [AtriumRoute("GET", "/api/users/missing")]
    ValueTask<AtriumResult<DynamicUserResponse>> GetMissingAsync(CancellationToken cancellationToken);

    [AtriumRoute("GET", "/api/users/ranged")]
    Task<DynamicUserResponse> GetRangedAsync(
        [FromQuery(Name = "skip")][Range(1, 100)] int skip,
        CancellationToken cancellationToken);
}

/// <summary>
/// A contract that declares its routes on a base it inherits — the CRUD-shaped case. The base is generic, so
/// the generator never visited it as a service, and reading only the members declared on the derived type
/// dropped these endpoints without a diagnostic: the caller met a 404 that looked like a routing bug.
/// </summary>
public interface IReadOnlyContract<TResponse>
{
    [AtriumRoute("GET", "/api/crud/{id}")]
    Task<TResponse> ReadAsync([FromRoute(Name = "id")] int id, CancellationToken cancellationToken);
}

public interface ICrudApplicationService : IApplicationService, IReadOnlyContract<DynamicUserResponse>;

public sealed class TestCrudApplicationService : ICrudApplicationService
{
    public Task<DynamicUserResponse> ReadAsync(int id, CancellationToken cancellationToken)
        => Task.FromResult(new DynamicUserResponse(id, false, "from-base-contract", 0));
}

public sealed class TestUserApplicationService : IUserApplicationService
{
    public Task<DynamicUserResponse> GetAsync(
        int id,
        bool includeDetails,
        CancellationToken cancellationToken,
        int count)
        => Task.FromResult(new DynamicUserResponse(id, includeDetails, null, count));

    public Task GetAdminReportAsync(CancellationToken cancellationToken)
        => Task.CompletedTask;

    public Task<DynamicUserResponse> CreateAsync(
        DynamicCreateUserRequest request,
        CancellationToken cancellationToken)
        => Task.FromResult(new DynamicUserResponse(0, false, request.Name, 0));

    public Task<DynamicUserResponse> GetRangedAsync(int skip, CancellationToken cancellationToken)
        => Task.FromResult(new DynamicUserResponse(skip, false, null, skip));

    public ValueTask<AtriumResult<DynamicUserResponse>> GetMissingAsync(CancellationToken cancellationToken)
        => ValueTask.FromResult(
            AtriumResult<DynamicUserResponse>.Failure(
                new AtriumError("Users.NotFound", "The requested user was not found.")));
}

public sealed record DynamicCreateUserRequest(
    [property: Required(ErrorMessage = "Name is required.")] string? Name,
    [property: Required] DynamicAddressRequest? Address);

public sealed record DynamicAddressRequest(
    [property: Required(ErrorMessage = "City is required.")] string? City);

public sealed record DynamicUserResponse(int Id, bool IncludeDetails, string? Name, int Count);
