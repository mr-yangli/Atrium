using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Spark.AspNetCore;
using Spark.AspNetCore.Http;
using Spark.AspNetCore.Security;
using Spark.Authorization;
using Spark.Modularity;
using Spark.Results;
using Spark.Security;
using Xunit;

namespace Spark.Core.Tests;

public sealed class SparkAspNetCoreTests
{
    [Fact]
    public void SparkAspNetCoreModule_RegistersExceptionHandlerThroughModuleGraph()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSparkApplication<ApiHostModule>();
        using var provider = services.BuildServiceProvider();

        Assert.Contains(
            provider.GetServices<IExceptionHandler>(),
            handler => handler is SparkExceptionHandler);
    }

    [Fact]
    public void SparkSecurityModule_ProvidesAnonymousCurrentUserByDefault()
    {
        var services = new ServiceCollection();
        services.AddSparkApplication<SecurityHostModule>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var currentUser = scope.ServiceProvider.GetRequiredService<ICurrentUser>();

        Assert.False(currentUser.IsAuthenticated);
        Assert.Null(currentUser.Id);
        Assert.Null(currentUser.UserName);
        Assert.False(currentUser.IsInRole("admin"));
        Assert.Empty(currentUser.Claims);
    }

    [Fact]
    public void AspNetCoreCurrentUser_UsesAuthenticatedClaimsAndIgnoresSpoofedIdentity()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSparkApplication<ApiHostModule>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-User-Id"] = "spoofed-user";
        httpContext.User = new ClaimsPrincipal(
        [
            new ClaimsIdentity(
            [
                new Claim("sub", "spoofed-user"),
                new Claim(ClaimTypes.Role, "admin")
            ]),
            new ClaimsIdentity(
            [
                new Claim("sub", "authenticated-user"),
                new Claim(ClaimTypes.Name, "Ada"),
                new Claim(ClaimTypes.Role, "reader"),
                new Claim("tenant_id", "tenant-7")
            ], "test-authentication", ClaimTypes.Name, ClaimTypes.Role)
        ]);
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = httpContext;

        var currentUser = scope.ServiceProvider.GetRequiredService<ICurrentUser>();

        Assert.True(currentUser.IsAuthenticated);
        Assert.Equal("authenticated-user", currentUser.Id);
        Assert.Equal("Ada", currentUser.UserName);
        Assert.True(currentUser.IsInRole("reader"));
        Assert.False(currentUser.IsInRole("admin"));
        Assert.True(currentUser.HasClaim("tenant_id", "tenant-7"));
        Assert.DoesNotContain(currentUser.Claims, static claim => claim.Value == "spoofed-user");
    }

    [Fact]
    public async Task ToApiResult_WrapsSuccessDataAndTraceId()
    {
        var context = new DefaultHttpContext();
        context.TraceIdentifier = "trace-success";
        using var services = new ServiceCollection()
            .AddLogging()
            .AddOptions()
            .BuildServiceProvider();
        context.RequestServices = services;
        await using var body = new MemoryStream();
        context.Response.Body = body;
        var result = SparkResult<string>.Success("payload").ToApiResult(context);

        await result.ExecuteAsync(context);

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        body.Position = 0;
        using var document = await JsonDocument.ParseAsync(body);
        var root = document.RootElement;
        Assert.True(root.GetProperty("success").GetBoolean());
        Assert.Equal("payload", root.GetProperty("data").GetString());
        Assert.Equal("trace-success", root.GetProperty("traceId").GetString());
    }

    [Fact]
    public async Task ExceptionHandler_ReturnsSafeEnvelopeWithTraceId()
    {
        var context = new DefaultHttpContext();
        context.TraceIdentifier = "trace-123";
        await using var body = new MemoryStream();
        context.Response.Body = body;
        var handler = new SparkExceptionHandler(NullLogger<SparkExceptionHandler>.Instance);

        var handled = await handler.TryHandleAsync(
            context,
            new InvalidOperationException("private database detail"),
            TestContext.Current.CancellationToken);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);

        body.Position = 0;
        using var document = await JsonDocument.ParseAsync(body);
        var root = document.RootElement;
        Assert.False(root.GetProperty("success").GetBoolean());
        Assert.Equal("InternalServerError", root.GetProperty("code").GetString());
        Assert.Equal("trace-123", root.GetProperty("traceId").GetString());
        Assert.DoesNotContain("private database detail", root.GetRawText());
    }

    [Fact]
    public async Task ExceptionHandler_MapsForbiddenExceptionTo403Envelope()
    {
        var context = new DefaultHttpContext();
        context.TraceIdentifier = "trace-forbidden";
        await using var body = new MemoryStream();
        context.Response.Body = body;
        var handler = new SparkExceptionHandler(NullLogger<SparkExceptionHandler>.Instance);

        var handled = await handler.TryHandleAsync(
            context,
            new SparkForbiddenException("Authz.ResourceDenied", "Not allowed.", "Orders.Refund"),
            TestContext.Current.CancellationToken);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        body.Position = 0;
        using var document = await JsonDocument.ParseAsync(body);
        var root = document.RootElement;
        Assert.False(root.GetProperty("success").GetBoolean());
        Assert.Equal("Authz.ResourceDenied", root.GetProperty("code").GetString());
        Assert.Equal("Not allowed.", root.GetProperty("message").GetString());
        Assert.Equal("trace-forbidden", root.GetProperty("traceId").GetString());
    }

    [Fact]
    public async Task ToApiResult_MapsFailureAndPreservesApplicationError()
    {
        var context = new DefaultHttpContext();
        context.TraceIdentifier = "trace-456";
        using var services = new ServiceCollection()
            .AddLogging()
            .AddOptions()
            .BuildServiceProvider();
        context.RequestServices = services;
        await using var body = new MemoryStream();
        context.Response.Body = body;
        var error = new SparkError("Orders.Conflict", "The order cannot be changed.");
        var result = SparkResult<string>.Failure(error)
            .ToApiResult(context, StatusCodes.Status409Conflict);

        await result.ExecuteAsync(context);

        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
        body.Position = 0;
        using var document = await JsonDocument.ParseAsync(body);
        Assert.Equal("Orders.Conflict", document.RootElement.GetProperty("code").GetString());
        Assert.Equal("trace-456", document.RootElement.GetProperty("traceId").GetString());
    }

    [Fact]
    public void ToApiResult_RejectsSuccessStatusForFailure()
    {
        var context = new DefaultHttpContext();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SparkResult<string>.Failure(new SparkError("Bad", "Invalid."))
                .ToApiResult(context, StatusCodes.Status200OK));
    }

    [DependsOn(typeof(SparkAspNetCoreModule))]
    public sealed class ApiHostModule : SparkModule;

    [DependsOn(typeof(SparkSecurityModule))]
    public sealed class SecurityHostModule : SparkModule;
}
