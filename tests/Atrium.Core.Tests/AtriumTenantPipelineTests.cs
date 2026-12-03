using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Atrium.AspNetCore;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.Security;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Exercises tenant resolution through a real pipeline, where the authenticated principal and the
/// request values that a client can forge both matter.
/// </summary>
public sealed class AtriumTenantPipelineTests
{
    [Fact]
    public async Task TrustedDomain_SelectsTenantWithoutMembershipData()
    {
        await using var application = await StartApplicationAsync(allowClientSelection: false);
        using var client = CreateClient(application);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/tenant");
        request.Headers.Host = "acme.test";

        using var response = await client.SendAsync(request);
        var body = await ReadAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, body.GetProperty("id").GetInt64());
        Assert.Equal("Domain", body.GetProperty("source").GetString());
    }

    [Fact]
    public async Task SpoofedDomainWithoutMapping_FallsBackToHost()
    {
        await using var application = await StartApplicationAsync(allowClientSelection: false);
        using var client = CreateClient(application);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/tenant");
        request.Headers.Host = "attacker.test";

        using var response = await client.SendAsync(request);
        var body = await ReadAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("id").ValueKind);
    }

    [Fact]
    public async Task HeaderCandidate_WithoutAuthenticationIsRejected()
    {
        await using var application = await StartApplicationAsync(
            allowClientSelection: true,
            validator: new StaticMemberValidator());
        using var client = CreateClient(application);

        using var response = await client.SendAsync(CreateTenantRequest("acme"));
        using var error = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("Tenants.NotPermitted", error.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task HeaderCandidate_WithVerifiedMembershipSelectsTenant()
    {
        await using var application = await StartApplicationAsync(
            allowClientSelection: true,
            validator: new StaticMemberValidator(("user-7", 1)));
        using var client = CreateClient(application);

        var request = CreateTenantRequest("acme");
        request.Headers.Add("X-Test-Principal", "user-7");
        using var response = await client.SendAsync(request);
        var body = await ReadAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, body.GetProperty("id").GetInt64());
        Assert.Equal("Header", body.GetProperty("source").GetString());
    }

    [Fact]
    public async Task HeaderCandidate_ForForeignTenantIsRejected()
    {
        await using var application = await StartApplicationAsync(
            allowClientSelection: true,
            validator: new StaticMemberValidator(("user-7", 1)));
        using var client = CreateClient(application);

        var request = CreateTenantRequest("globex");
        request.Headers.Add("X-Test-Principal", "user-7");
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task HeaderCandidate_ContradictingTokenTenantIsRejected()
    {
        await using var application = await StartApplicationAsync(
            allowClientSelection: true,
            validator: new StaticMemberValidator(("user-7", 1), ("user-7", 2)));
        using var client = CreateClient(application);

        var request = CreateTenantRequest("acme");
        // The token is scoped to globex, so the header cannot move the request into acme.
        request.Headers.Add("X-Test-Principal", "user-7;tenant=2");
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task TokenTenantClaim_SelectsTenantWithoutRequestValue()
    {
        await using var application = await StartApplicationAsync();
        using var client = CreateClient(application);

        var request = new HttpRequestMessage(HttpMethod.Get, "/tenant");
        request.Headers.Add("X-Test-Principal", "user-7;tenant=2");
        using var response = await client.SendAsync(request);
        var body = await ReadAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2L, body.GetProperty("id").GetInt64());
        Assert.Equal("Claim", body.GetProperty("source").GetString());
    }

    [Fact]
    public async Task UnknownTenantValue_IsRejectedInsteadOfServingHost()
    {
        await using var application = await StartApplicationAsync(
            allowClientSelection: true,
            validator: new StaticMemberValidator(("user-7", 1)));
        using var client = CreateClient(application);

        var request = CreateTenantRequest("ghost");
        request.Headers.Add("X-Test-Principal", "user-7");
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ClientSelectionDisabled_IgnoresHeaderCandidate()
    {
        await using var application = await StartApplicationAsync(allowClientSelection: false);
        using var client = CreateClient(application);

        var request = CreateTenantRequest("acme");
        request.Headers.Add("X-Test-Principal", "user-7;tenant=2");
        using var response = await client.SendAsync(request);
        var body = await ReadAsync(response);

        // The header is never consulted, so only the token's own tenant remains authoritative.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2L, body.GetProperty("id").GetInt64());
    }

    [Fact]
    public async Task AmbiguousTenantHeaders_AreRejected()
    {
        await using var application = await StartApplicationAsync(
            allowClientSelection: true,
            validator: new StaticMemberValidator(("user-7", 1)));
        using var client = CreateClient(application);

        var request = new HttpRequestMessage(HttpMethod.Get, "/tenant");
        request.Headers.TryAddWithoutValidation("X-Test-Principal", "user-7");
        request.Headers.TryAddWithoutValidation("__tenant", new[] { "acme", "globex" });
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AllowClientSelection_WithoutMembershipValidatorFailsStartup()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddAtriumApplication<TenancyHostModule>();
        builder.Services.Configure<AtriumMultiTenancyOptions>(options =>
        {
            options.Tenants.Add(new TenantDefinition { Id = 1, Key = "acme", Name = "Acme" });
            options.AllowClientTenantSelection = true;
        });
        await using var application = builder.Build();

        var exception = await Assert.ThrowsAsync<AtriumModuleException>(() => application.StartAsync());
        Assert.Contains("ITenantMemberValidator", exception.InnerException!.Message, StringComparison.Ordinal);
    }

    static HttpRequestMessage CreateTenantRequest(string tenant)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/tenant");
        request.Headers.Add("__tenant", tenant);
        return request;
    }

    static async Task<WebApplication> StartApplicationAsync(
        bool allowClientSelection = false,
        ITenantMemberValidator? validator = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddAtriumApplication<TenancyHostModule>();
        builder.Services.Configure<AtriumMultiTenancyOptions>(options =>
        {
            options.Tenants.Add(new TenantDefinition { Id = 1, Key = "acme", Name = "Acme" });
            options.Tenants.Add(new TenantDefinition { Id = 2, Key = "globex", Name = "Globex" });
            options.DomainMappings.Add(new TenantDomainMapping("acme.test", "acme"));
            options.AllowClientTenantSelection = allowClientSelection;
        });
        if (validator is not null)
        {
            builder.Services.AddSingleton(validator);
        }

        builder.Services
            .AddAuthentication(TestPrincipalAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestPrincipalAuthenticationHandler>(
                TestPrincipalAuthenticationHandler.SchemeName,
                static _ => { });

        var application = builder.Build();
        application.UseRouting();
        application.UseAuthentication();
        application.UseAtriumTenantResolution();
        application.MapGet("/tenant", (
            ICurrentTenant currentTenant,
            ITenantResolutionContext resolutionContext) =>
            Microsoft.AspNetCore.Http.Results.Json(new
            {
                id = currentTenant.Id,
                key = currentTenant.Key,
                source = resolutionContext.Resolution?.Source.ToString(),
            }));
        await application.StartAsync();
        return application;
    }

    static HttpClient CreateClient(WebApplication application)
    {
        var server = application.Services.GetRequiredService<IServer>();
        var address = server.Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return new HttpClient { BaseAddress = new Uri(address) };
    }

    static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return document.RootElement.Clone();
    }

    [DependsOn(typeof(AtriumAspNetCoreModule))]
    sealed class TenancyHostModule : AtriumModule;

    /// <summary>Test-only scheme that materializes the principal a request claims to carry.</summary>
    sealed class TestPrincipalAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "atrium-test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var value = Request.Headers["X-Test-Principal"];
            if (value.Count != 1 || string.IsNullOrWhiteSpace(value[0]))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var segments = value[0]!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, segments[0])],
                SchemeName,
                ClaimTypes.Name,
                ClaimTypes.Role);
            foreach (var segment in segments.Skip(1))
            {
                var pair = segment.Split('=', 2);
                identity.AddClaim(new Claim(pair[0], pair[1]));
            }

            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }

    /// <summary>Membership stand-in until the identity module supplies the real record set.</summary>
    sealed class StaticMemberValidator(params (string UserId, long TenantId)[] members) : ITenantMemberValidator
    {
        public ValueTask<bool> IsMemberAsync(
            string? userId,
            long tenantId,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(userId is not null
                && members.Any(member => member.UserId == userId && member.TenantId == tenantId));
    }
}
