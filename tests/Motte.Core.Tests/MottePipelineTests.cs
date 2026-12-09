using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Motte.AspNetCore;
using Motte.Modularity;
using Xunit;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace Motte.Core.Tests;

/// <summary>
/// Runs <c>UseMottePipeline()</c> against a live host. The composition is the thing being tested: order is
/// what makes the pieces correct, and only a real pipeline shows whether a step landed where its assumption
/// holds.
/// </summary>
public sealed class MottePipelineTests : IAsyncLifetime
{
    readonly List<WebApplication> _hosts = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var application in _hosts)
        {
            await application.StopAsync();
            await application.DisposeAsync();
        }
    }

    [Fact]
    public async Task CorrelationAdoptsTheCallersIdAndEchoesItOnTheResponse()
    {
        var (client, _) = await StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/pipeline/who");
        request.Headers.Add("X-Correlation-Id", "corr-77");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        Assert.Equal("corr-77", Assert.Single(response.Headers.GetValues("X-Correlation-Id")));
        // Whatever the caller said must be what the endpoint and the log got, not a fresh value.
        Assert.Equal("corr-77", (await EchoAsync(response))[0]);
    }

    [Fact]
    public async Task CorrelationIgnoresAValueTooLongToBeAnIdentifier()
    {
        var (client, _) = await StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/pipeline/who");
        request.Headers.Add("X-Correlation-Id", new string('x', 400));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        var echoed = Assert.Single(response.Headers.GetValues("X-Correlation-Id"));
        Assert.True(echoed.Length <= 128, $"a caller-supplied value was echoed unbounded: {echoed.Length}");
    }

    [Fact]
    public async Task ForwardedHeadersAreAppliedOnlyFromANamedProxy()
    {
        var (client, _) = await StartAsync(static options =>
        {
            options.ForwardedHeaders.Enabled = true;
            options.ForwardedHeaders.KnownProxies.Add("127.0.0.1");
        });

        using var message = new HttpRequestMessage(HttpMethod.Get, "/pipeline/who");
        message.Headers.Add("X-Forwarded-For", "203.0.113.9");
        using var response = await client.SendAsync(message, TestContext.Current.CancellationToken);

        // The whole reason this step exists: without it every anonymous client behind one proxy is the proxy.
        Assert.Equal("203.0.113.9", (await EchoAsync(response))[1]);
    }

    [Fact]
    public async Task ForwardedHeadersAreIgnoredWhenTheHostDidNotAskForThem()
    {
        var (client, _) = await StartAsync();
        using var message = new HttpRequestMessage(HttpMethod.Get, "/pipeline/who");
        message.Headers.Add("X-Forwarded-For", "203.0.113.9");
        using var response = await client.SendAsync(message, TestContext.Current.CancellationToken);

        Assert.Equal(IPAddress.Loopback.ToString(), (await EchoAsync(response))[1]);
    }

    [Fact]
    public async Task EnablingForwardedHeadersWithoutNamingAProxyRefusesToStart()
    {
        // An empty trust list means everyone is trusted, so a client could pick the address the rate limiter,
        // the anonymous idempotency partition, and the audit row all key on.
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => StartRawAsync(static options => options.ForwardedHeaders.Enabled = true));
        Assert.Contains("KnownProxies", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ForwardedHeadersFromAnUnlistedLoopbackPeerAreIgnored()
    {
        // ASP.NET Core seeds its trust list with the loopback ranges, and a request from there is what a
        // sidecar or an SSRF to the Kestrel port produces. Leaving the seed in place lets that caller pick
        // the address the rate limiter, the anonymous idempotency partition, and the audit row all key on,
        // while the configuration says only the named proxy is a peer.
        var (client, _) = await StartAsync(static options =>
        {
            options.ForwardedHeaders.Enabled = true;
            options.ForwardedHeaders.KnownProxies.Add("10.0.0.5");
        });

        using var message = new HttpRequestMessage(HttpMethod.Get, "/pipeline/who");
        message.Headers.Add("X-Forwarded-For", "203.0.113.9");
        using var response = await client.SendAsync(message, TestContext.Current.CancellationToken);

        Assert.Equal(IPAddress.Loopback.ToString(), (await EchoAsync(response))[1]);
    }

    [Fact]
    public async Task CorrelationIdSurvivesTheErrorEnvelope()
    {
        // The reason the id is echoed at all is that a failed request is the one a caller quotes, and the
        // error writer resets the response before writing its envelope.
        var (client, _) = await StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/pipeline/fault");
        request.Headers.Add("X-Correlation-Id", "corr-fail");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("corr-fail", Assert.Single(response.Headers.GetValues("X-Correlation-Id")));
    }

    static readonly char[] Separator = ['|'];

    // The endpoint reports "correlation|address", the two facts the pipeline decides about a request.
    static async Task<string[]> EchoAsync(HttpResponseMessage response)
        => (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Split(Separator);

    async Task<(HttpClient Client, WebApplication Application)> StartAsync(
        Action<MotteAspNetCoreOptions>? configure = null)
    {
        var application = await StartRawAsync(configure);
        var address = application.Services.GetRequiredService<
            Microsoft.AspNetCore.Hosting.Server.IServer>().Features
            .Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses.Single();
        return (new HttpClient { BaseAddress = new Uri(address) }, application);
    }

    async Task<WebApplication> StartRawAsync(Action<MotteAspNetCoreOptions>? configure)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddMotteApplication<PipelineHostModule>();
        var application = builder.Build();
        application.UseMottePipeline(configure);
        application.MapGet("/pipeline/who", (HttpContext context) =>
        {
            var correlation = context.RequestServices
                .GetRequiredService<Motte.Security.IMotteCorrelationIdProvider>();
            // The endpoint reports both facts a downstream component would trust.
            return HttpResults.Text(
                $"{correlation.CorrelationId}|{context.Connection.RemoteIpAddress}");
        });
        application.MapGet("/pipeline/fault", (HttpContext _) =>
            throw new InvalidOperationException("the pipeline test faulted on purpose"));
        await application.StartAsync(TestContext.Current.CancellationToken);
        _hosts.Add(application);
        return application;
    }
}

[DependsOn(typeof(MotteAspNetCoreModule))]
sealed class PipelineHostModule : MotteModule;
