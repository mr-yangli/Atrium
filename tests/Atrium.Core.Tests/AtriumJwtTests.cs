using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using QuickSql;
using QuickSql.Schema;
using Atrium.AspNetCore;
using Atrium.AspNetCore.HttpApi;
using Atrium.AspNetCore.Scalar;
using Atrium.AspNetCore.Scalar.DependencyInjection;
using Atrium.Authentication.Jwt;
using Atrium.Authorization;
using Atrium.Data;
using Atrium.Identity;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.QuickSql;
using Atrium.Security;
using Xunit;

namespace Atrium.Core.Tests;

public sealed class AtriumAccessTokenIssuerTests
{
    static readonly byte[] Secret = new byte[32];
    static readonly byte[] OtherSecret = new byte[32];

    static AtriumAccessTokenIssuerTests()
    {
        System.Security.Cryptography.RandomNumberGenerator.Fill(Secret);
        System.Security.Cryptography.RandomNumberGenerator.Fill(OtherSecret);
    }

    [Fact]
    public void Issue_EncodesSubjectTenantRolesAndStamp()
    {
        var issuer = CreateIssuer();
        var user = TestUser();

        var token = issuer.Issue(user, ["editors", "reviewers"]);
        var reader = new JwtSecurityTokenHandler().ReadJwtToken(token.Token);

        Assert.Equal("12345", reader.Subject);
        Assert.Equal("1", reader.Claims.Single(claim => claim.Type == AtriumTenantClaimTypes.TenantId).Value);
        Assert.Equal("ada", reader.Claims.Single(claim => claim.Type == "name").Value);
        Assert.Equal(
            ["editors", "reviewers"],
            reader.Claims.Where(claim => claim.Type == "role").Select(claim => claim.Value).ToArray());
        Assert.Equal("stamp-1", reader.Claims.Single(claim => claim.Type == AtriumJwtOptions.SecurityStampClaim).Value);
        Assert.Equal("key-1", reader.Header.Kid);
        Assert.Equal("atrium-test", reader.Issuer);
        Assert.InRange(reader.ValidTo.ToUniversalTime() - token.ExpiresAtUtc, TimeSpan.FromSeconds(-1), TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task ValidateAsync_AcceptsItsOwnToken()
    {
        var issuer = CreateIssuer();
        var token = issuer.Issue(TestUser(), ["editors"]);

        var result = await issuer.ValidateAsync(token.Token);

        Assert.True(result.IsValid, result.Failure);
        Assert.Equal(12345L, result.UserId);
        Assert.Equal("acme", TenantKey(result.TenantId));
    }

    [Fact]
    public async Task ValidateAsync_RejectsTamperedPayload()
    {
        var issuer = CreateIssuer();
        var token = issuer.Issue(TestUser(), ["editors"]);
        var segments = token.Token.Split('.');
        var swapped = string.Join('.', segments[0], Reverse(segments[1]), segments[2]);

        Assert.True(await issuer.ValidateAsync(swapped) is { IsValid: false });
        Assert.True(await issuer.ValidateAsync(token.Token + "x") is { IsValid: false });

        static string Reverse(string value)
        {
            var characters = value.ToCharArray();
            Array.Reverse(characters);
            return new string(characters);
        }
    }

    [Fact]
    public async Task ValidateAsync_RejectsForeignIssuerAndAudience()
    {
        var issuer = CreateIssuer();
        var token = issuer.Issue(TestUser(), []);

        var wrongIssuer = CreateIssuer(options => options.Issuer = "someone-else");
        var wrongAudience = CreateIssuer(options => options.Audience = "other-api");

        Assert.True((await wrongIssuer.ValidateAsync(token.Token)).IsValid == false);
        Assert.True((await wrongAudience.ValidateAsync(token.Token)).IsValid == false);
    }

    [Fact]
    public async Task ValidateAsync_RejectsTokenSignedWithAnotherKey()
    {
        var issuer = CreateIssuer(options =>
        {
            options.SigningKeys.Clear();
            options.SigningKeys.Add(Key("key-1", OtherSecret));
        });
        var token = issuer.Issue(TestUser(), []);

        Assert.False((await CreateIssuer().ValidateAsync(token.Token)).IsValid);
    }

    [Fact]
    public async Task ValidateAsync_RejectsUnsignedToken()
    {
        var issuer = CreateIssuer();
        var header = Base64UrlEncode("{\"alg\":\"none\",\"typ\":\"JWT\"}");
        var payload = Base64UrlEncode("{\"sub\":\"12345\",\"iss\":\"atrium-test\",\"aud\":\"atrium-test-api\"}");

        var result = await issuer.ValidateAsync($"{header}.{payload}.");

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task ValidateAsync_RejectsExpiredTokenBeyondSkew()
    {
        // IdentityModel compares nbf/exp against the system clock, so the issuing clock is shifted
        // backwards instead of advancing a fake clock.
        var withinSkew = CreateIssuer(clock: new TestTimeProvider(DateTimeOffset.UtcNow.AddMinutes(-5).AddSeconds(-30)));
        var recent = withinSkew.Issue(TestUser(), []);
        Assert.True((await withinSkew.ValidateAsync(recent.Token)).IsValid);

        var expired = CreateIssuer(clock: new TestTimeProvider(DateTimeOffset.UtcNow.AddMinutes(-10)));
        var stale = expired.Issue(TestUser(), []);
        Assert.False((await expired.ValidateAsync(stale.Token)).IsValid);
    }

    [Fact]
    public async Task ValidationAcceptsRotatedKeyUntilItsWindowCloses()
    {
        var clock = new TestTimeProvider(DateTimeOffset.UtcNow);
        var oldKey = Key("key-1", Secret);
        var issuer = CreateIssuer(options =>
        {
            options.SigningKeys.Clear();
            options.SigningKeys.Add(oldKey);
        }, clock: clock);
        var token = issuer.Issue(TestUser(), []);

        // Rotation overlap: the new key signs while the old one still validates issued tokens.
        var rotated = CreateIssuer(options =>
        {
            options.SigningKeys.Clear();
            options.SigningKeys.Add(new AtriumJwtSigningKey
            {
                KeyId = "key-2",
                Base64Secret = Convert.ToBase64String(OtherSecret),
                IsActiveForSigning = true,
            });
            options.SigningKeys.Add(inactive(oldKey));
        }, clock: clock);

        Assert.True((await rotated.ValidateAsync(token.Token)).IsValid);

        var retired = CreateIssuer(options =>
        {
            options.SigningKeys.Clear();
            options.SigningKeys.Add(new AtriumJwtSigningKey
            {
                KeyId = "key-2",
                Base64Secret = Convert.ToBase64String(OtherSecret),
                IsActiveForSigning = true,
            });
            options.SigningKeys.Add(new AtriumJwtSigningKey
            {
                KeyId = "key-1",
                Base64Secret = Convert.ToBase64String(Secret),
                ExpiresUtc = clock.GetUtcNow().UtcDateTime,
            });
        }, clock: clock);

        Assert.False((await retired.ValidateAsync(token.Token)).IsValid);
    }

    [Fact]
    public async Task ValidateAsync_RejectsAlgorithmSubstitutionWithSameSecret()
    {
        // Re-signing with HS512 under the same secret must not be accepted as an HS256 token.
        var secret = System.Security.Cryptography.RandomNumberGenerator.GetBytes(64);
        var key = new SymmetricSecurityKey(secret) { KeyId = "shared" };
        var handler = new JsonWebTokenHandler();
        var substituted = handler.CreateToken(new SecurityTokenDescriptor
        {
            Subject = new System.Security.Claims.ClaimsIdentity(
                [new System.Security.Claims.Claim(Microsoft.IdentityModel.JsonWebTokens.JwtRegisteredClaimNames.Sub, "12345")]),
            Issuer = "atrium-test",
            Audience = "atrium-test-api",
            NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha512),
        });

        var options = new AtriumJwtOptions { Issuer = "atrium-test", Audience = "atrium-test-api" };
        options.SigningKeys.Add(new AtriumJwtSigningKey
        {
            KeyId = "shared",
            Base64Secret = Convert.ToBase64String(secret),
            IsActiveForSigning = true,
        });
        var verifier = new AtriumAccessTokenIssuer(
            new OptionsWrapper<AtriumJwtOptions>(options),
            new TestTimeProvider(DateTimeOffset.UtcNow));

        Assert.False((await verifier.ValidateAsync(substituted)).IsValid);
    }

    [Fact]
    public void Options_RejectUnusableKeyMaterial()
    {
        Assert.Throws<InvalidOperationException>(() => CreateIssuer(options => options.SigningKeys.Clear()));

        Assert.Throws<InvalidOperationException>(() => CreateIssuer(options =>
        {
            options.SigningKeys.Add(new AtriumJwtSigningKey { KeyId = "short", Base64Secret = Convert.ToBase64String(new byte[16]) });
        }));

        Assert.Throws<InvalidOperationException>(() => CreateIssuer(options =>
        {
            options.SigningKeys.Add(new AtriumJwtSigningKey { KeyId = "broken", Base64Secret = "not base64!!" });
        }));

        Assert.Throws<InvalidOperationException>(() => CreateIssuer(options =>
        {
            options.SigningKeys.Add(Key("dup", Secret));
            options.SigningKeys.Add(Key("dup", OtherSecret));
        }));

        Assert.Throws<InvalidOperationException>(() => CreateIssuer(options =>
        {
            options.SigningKeys.Clear();
            options.SigningKeys.Add(Key("a", Secret));
            options.SigningKeys.Add(Key("b", OtherSecret));
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => CreateIssuer(options =>
        {
            options.AccessTokenLifetime = TimeSpan.FromHours(2);
        }));
    }

    [Fact]
    public void Issue_RejectsAccountWithoutStamp()
    {
        var issuer = CreateIssuer();

        Assert.Throws<ArgumentException>(() => issuer.Issue(new AtriumUser { Id = 1, UserName = "ada" }, []));
    }

    static string TenantKey(long? tenantId) => tenantId switch
    {
        1 => "acme",
        _ => tenantId?.ToString() ?? "host",
    };

    static AtriumJwtSigningKey inactive(AtriumJwtSigningKey key) => new()
    {
        KeyId = key.KeyId,
        Base64Secret = key.Base64Secret,
        NotBeforeUtc = key.NotBeforeUtc,
        ExpiresUtc = key.ExpiresUtc,
    };

    static AtriumJwtSigningKey Key(string keyId, byte[] secret) => new()
    {
        KeyId = keyId,
        Base64Secret = Convert.ToBase64String(secret),
        IsActiveForSigning = true,
    };

    static string Base64UrlEncode(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
        .TrimEnd('=')
        .Replace('+', '-')
        .Replace('/', '_');

    static AtriumUser TestUser() => new()
    {
        Id = 12345,
        UserName = "ada",
        TenantId = 1,
        SecurityStamp = "stamp-1",
    };

    static AtriumAccessTokenIssuer CreateIssuer(
        Action<AtriumJwtOptions>? configure = null,
        TestTimeProvider? clock = null)
    {
        var options = new AtriumJwtOptions
        {
            Issuer = "atrium-test",
            Audience = "atrium-test-api",
            AccessTokenLifetime = TimeSpan.FromMinutes(5),
            ClockSkew = TimeSpan.FromMinutes(1),
        };
        options.SigningKeys.Add(Key("key-1", Secret));
        configure?.Invoke(options);
        return new AtriumAccessTokenIssuer(
            new OptionsWrapper<AtriumJwtOptions>(options),
            clock ?? new TestTimeProvider(DateTimeOffset.UtcNow));
    }
}

/// <summary>
/// Runs the authentication endpoints through a real host, because the pieces that matter here are the
/// bearer handler, tenant resolution, and authorization working in one pipeline.
/// </summary>
public sealed class AtriumJwtPipelineTests : IDisposable
{
    readonly string _database = Path.Combine(Path.GetTempPath(), $"atrium-jwt-{Guid.NewGuid():N}.db");
    readonly WebApplication _application;

    public AtriumJwtPipelineTests()
    {
        _application = StartApplicationAsync();
    }

    public void Dispose()
    {
        _application.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_database))
        {
            File.Delete(_database);
        }
    }

    [Fact]
    public async Task LoginThenBearerReachesProtectedEndpoint()
    {
        using var anonymousClient = CreateClient();
        using var client = CreateClient();

        var signedIn = await LoginAsync(client, "ada", "Password1234");
        var anonymous = await anonymousClient.GetAsync("/api/protected/me");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", signedIn.AccessToken);
        using var protectedResponse = await client.GetAsync("/api/protected/me");
        var protectedBody = await protectedResponse.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.True(protectedResponse.StatusCode == HttpStatusCode.OK, $"{protectedResponse.StatusCode} {string.Join("|", protectedResponse.Headers.WwwAuthenticate)} :: {protectedBody}");
        using var document = System.Text.Json.JsonDocument.Parse(protectedBody);
        var body = document.RootElement.GetProperty("data");
        Assert.Equal(signedIn.UserId, body.GetProperty("userId").GetInt64());
        Assert.Equal(1, body.GetProperty("tenantId").GetInt32());
        Assert.True(body.GetProperty("isAuthenticated").GetBoolean());
        Assert.Equal("editors", body.GetProperty("roles")[0].GetString());
    }

    [Fact]
    public async Task Login_IsRejectedForWrongPasswordAndUnmappedHost()
    {
        using var client = CreateClient();
        var wrong = await client.PostAsync("/api/auth/login", Json(new AtriumLoginRequest
        {
            UserName = "ada",
            Password = "wrong-password",
        }));

        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        // An unmapped host resolves to the host scope, where no tenant account exists to authenticate.
        using var hostScope = CreateClient("unmapped.test");
        var outsideTenant = await hostScope.PostAsync("/api/auth/login", Json(new AtriumLoginRequest
        {
            UserName = "ada",
            Password = "Password1234",
        }));
        Assert.Equal(HttpStatusCode.Unauthorized, outsideTenant.StatusCode);
    }

    [Fact]
    public async Task OpenApiDocument_DeclaresTheBearerScheme()
    {
        using var client = CreateClient();

        // The documentation must describe the scheme the pipeline really validates.
        using var document = await JsonDocAsync(await client.GetAsync("/openapi/v1.json"));
        var scheme = document.RootElement.GetProperty("components").GetProperty("securitySchemes").GetProperty("bearer");

        Assert.Equal("http", scheme.GetProperty("type").GetString());
        Assert.Equal("bearer", scheme.GetProperty("scheme").GetString());
        Assert.Equal("JWT", scheme.GetProperty("bearerFormat").GetString());
    }

    [Fact]
    public async Task Refresh_RotatesOnceAndRevokeEndsTheChain()
    {
        using var client = CreateClient();
        var signedIn = await LoginAsync(client, "ada", "Password1234");

        var refreshed = await client.PostAsync("/api/auth/refresh", Json(new AtriumRefreshRequest
        {
            RefreshToken = signedIn.RefreshToken,
        }));
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var rotated = await ReadTokensAsync(refreshed);

        var replay = await client.PostAsync("/api/auth/refresh", Json(new AtriumRefreshRequest
        {
            RefreshToken = signedIn.RefreshToken,
        }));
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        using var replayError = await JsonDocAsync(replay);
        Assert.Equal("Identity.RefreshTokenReused", replayError.RootElement.GetProperty("code").GetString());

        // The reuse detection revoked the family, so even the newest token is dead.
        var afterReuse = await client.PostAsync("/api/auth/refresh", Json(new AtriumRefreshRequest
        {
            RefreshToken = rotated.RefreshToken,
        }));
        Assert.Equal(HttpStatusCode.Unauthorized, afterReuse.StatusCode);
    }

    [Fact]
    public async Task Logout_RevokesThePresentedToken()
    {
        using var client = CreateClient();
        var signedIn = await LoginAsync(client, "ada", "Password1234");

        var logout = await client.PostAsync("/api/auth/logout", Json(new AtriumRefreshRequest
        {
            RefreshToken = signedIn.RefreshToken,
        }));
        Assert.Equal(HttpStatusCode.OK, logout.StatusCode);

        var refresh = await client.PostAsync("/api/auth/refresh", Json(new AtriumRefreshRequest
        {
            RefreshToken = signedIn.RefreshToken,
        }));
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    [Fact]
    public async Task PasswordChange_StrandsOutstandingRefreshTokens()
    {
        using var client = CreateClient();
        var signedIn = await LoginAsync(client, "ada", "Password1234");
        var user = await FindUserIdAsync("ada");

        using (var scope = _application.Services.CreateScope())
        {
            using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(await RequireTenantAsync("acme"));
            var users = scope.ServiceProvider.GetRequiredService<IAtriumUserManager>();
            Assert.True((await users.ChangePasswordAsync(user, "Password1234", "Another1Password")).IsSuccess);
        }

        var refresh = await client.PostAsync("/api/auth/refresh", Json(new AtriumRefreshRequest
        {
            RefreshToken = signedIn.RefreshToken,
        }));
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        using var error = await JsonDocAsync(refresh);
        Assert.Equal("Identity.RefreshTokenInvalid", error.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task PermissionGrantControlsTheProtectedEndpoint()
    {
        using var client = CreateClient();
        var signedIn = await LoginAsync(client, "grace", "Password1234");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", signedIn.AccessToken);

        var forbidden = await client.GetAsync("/api/protected/me");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using (var scope = _application.Services.CreateScope())
        {
            using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(await RequireTenantAsync("acme"));
            var grants = scope.ServiceProvider.GetRequiredService<IAtriumPermissionGrantManager>();
            Assert.True((await grants.SetAsync("R", "reviewers", ["Docs.Write"], isGranted: true)).IsSuccess);
        }

        var allowed = await client.GetAsync("/api/protected/me");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    async Task<long> FindUserIdAsync(string userName, string tenantKey = "acme")
    {
        using var scope = _application.Services.CreateScope();
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(await RequireTenantAsync(tenantKey)))
        {
            var user = await scope.ServiceProvider.GetRequiredService<IAtriumUserManager>().FindByNameAsync(userName);
            return user?.Id ?? throw new InvalidOperationException($"{userName} is missing from the fixture.");
        }
    }

    async Task<TenantInfo> RequireTenantAsync(string key)
        => await _application.Services.GetRequiredService<ITenantStore>().FindByKeyAsync(key, TestContext.Current.CancellationToken)
            ?? throw new InvalidOperationException($"{key} is missing from the fixture.");

    WebApplication StartApplicationAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddAtriumApplication<JwtHostModule>();
        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.AddAtriumJwt(options =>
        {
            options.Issuer = "atrium-integration";
            options.Audience = "atrium-integration-api";
            options.AccessTokenLifetime = TimeSpan.FromMinutes(5);
            options.SigningKeys.Add(new AtriumJwtSigningKey
            {
                KeyId = "integration-key",
                Base64Secret = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
                IsActiveForSigning = true,
            });
        });
        builder.Services.Configure<AtriumMultiTenancyOptions>(options =>
        {
            options.Tenants.Add(new TenantDefinition { Id = 1, Key = "acme", Name = "Acme" });
            options.Tenants.Add(new TenantDefinition { Id = 2, Key = "globex", Name = "Globex" });
            options.DomainMappings.Add(new TenantDomainMapping("acme.test", "acme"));
            options.AllowClientTenantSelection = true;
        });
        builder.Services.Configure<AtriumIdentityOptions>(options => options.PasswordIterations = 1_000);
        builder.Services.AddAtriumPermissionDefinitions();
        builder.Services.AddAtriumQuickSqlOrm(DbKind.Sqlite, $"Data Source={_database}", b =>
        {
            b.SchemaSync = SchemaSyncPolicy.Execute;
            b.ForceSchemaSync = true;
        });
        builder.Services.AddAtriumOpenApi();
        builder.Services.AddAuthorization();
        builder.Services.AddAtriumPermissionPolicies();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<IProtectedApplicationService, ProtectedApplicationService>();

        var application = builder.Build();
        AtriumQuickSqlSchema.SyncStructureAsync(application.Services).GetAwaiter().GetResult();
        SeedFixtureAsync(application.Services).GetAwaiter().GetResult();

        application.UseRouting();
        application.UseAuthentication();
        application.UseAtriumTenantResolution();
        application.UseAuthorization();
        application.UseAtriumExceptionHandler();
        application.MapAtriumOpenApi();
        application.MapAtriumAuthenticationJwtApplicationEndpoints();
        application.MapAtriumCoreTestsApplicationEndpoints();
        application.StartAsync().GetAwaiter().GetResult();
        return application;
    }

    static async Task SeedFixtureAsync(IServiceProvider services)
    {
        var acme = new TenantInfo(1, "acme", "Acme");
        var globex = new TenantInfo(2, "globex", "Globex");
        using (var scope = services.CreateScope())
        {
            var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            var users = scope.ServiceProvider.GetRequiredService<IAtriumUserManager>();
            var roles = scope.ServiceProvider.GetRequiredService<IAtriumRoleManager>();
            var grants = scope.ServiceProvider.GetRequiredService<IAtriumPermissionGrantManager>();

            using (currentTenant.Change(acme))
            {
                await roles.CreateAsync("editors");
                await roles.CreateAsync("reviewers");
                var ada = (await users.CreateAsync("ada", "Password1234")).Value;
                await roles.AddToRoleAsync(ada.Id, "editors");
                await roles.AddToRoleAsync(ada.Id, "reviewers");
                await grants.SetAsync("R", "editors", ["Docs.Write"], isGranted: true);
                var grace = (await users.CreateAsync("grace", "Password1234")).Value;
                await roles.AddToRoleAsync(grace.Id, "reviewers");
            }

            using (currentTenant.Change(globex))
            {
                await users.CreateAsync("ada", "Password1234");
                await users.CreateAsync("grace", "Password1234");
            }
        }
    }

    /// <summary>
    /// The tenant arrives through a trusted domain mapping: a login endpoint cannot rely on the
    /// <c>__tenant</c> header, because that candidate needs an authenticated subject to validate against.
    /// </summary>
    HttpClient CreateClient(string host = "acme.test")
    {
        var server = _application.Services.GetRequiredService<IServer>();
        var address = server.Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return new HttpClient { BaseAddress = new Uri(address), DefaultRequestHeaders = { Host = host } };
    }

    static StringContent Json(object payload)
        => new(System.Text.Json.JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    static async Task<System.Text.Json.JsonDocument> JsonDocAsync(HttpResponseMessage response)
        => await System.Text.Json.JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

    async Task<SignedIn> LoginAsync(HttpClient client, string userName, string password)
    {
        var response = await client.PostAsync("/api/auth/login", Json(new AtriumLoginRequest
        {
            UserName = userName,
            Password = password,
        }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tokens = await ReadTokensAsync(response);
        var handler = new JwtSecurityTokenHandler();
        var jwt = handler.ReadJwtToken(tokens.AccessToken);
        return new SignedIn(
            tokens.AccessToken,
            tokens.RefreshToken,
            long.Parse(jwt.Subject!, System.Globalization.CultureInfo.InvariantCulture));
    }

    static async Task<AtriumAuthTokenResponse> ReadTokensAsync(HttpResponseMessage response)
    {
        using var document = await JsonDocAsync(response);
        var data = document.RootElement.GetProperty("data");
        return new AtriumAuthTokenResponse(
            data.GetProperty("accessToken").GetString()!,
            data.GetProperty("expiresAtUtc").GetDateTime(),
            data.GetProperty("refreshToken").GetString()!);
    }

    [DependsOn(
        typeof(AtriumAuthenticationJwtModule),
        typeof(AtriumAuthorizationModule),
        typeof(AtriumAspNetCoreModule),
        typeof(AtriumMultiTenancyModule))]
    sealed class JwtHostModule : AtriumModule;

    readonly record struct SignedIn(string AccessToken, string RefreshToken, long UserId);
}

/// <summary>Protected surface used to observe authentication, tenancy, and permission checks together.</summary>
public interface IProtectedApplicationService : IApplicationService
{
    [Microsoft.AspNetCore.Authorization.Authorize("Docs.Write")]
    [AtriumRoute("GET", "/api/protected/me")]
    ValueTask<ProtectedEcho> MeAsync(CancellationToken cancellationToken);
}

public sealed record ProtectedEcho(
    bool IsAuthenticated,
    long? UserId,
    long? TenantId,
    IReadOnlyList<string> Roles);

public sealed class ProtectedApplicationService(
    ICurrentUser currentUser,
    ICurrentTenant currentTenant) : IProtectedApplicationService
{
    public ValueTask<ProtectedEcho> MeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var roles = new List<string>();
        foreach (var claim in currentUser.Claims)
        {
            if (string.Equals(claim.Type, "role", StringComparison.Ordinal))
            {
                roles.Add(claim.Value);
            }
        }

        var userId = long.TryParse(currentUser.Id, out var parsed) ? (long?)parsed : null;
        return ValueTask.FromResult(new ProtectedEcho(currentUser.IsAuthenticated, userId, currentTenant.Id, roles));
    }
}

/// <summary>Fixture helpers that keep the module wiring in one place.</summary>
public static class AtriumJwtFixtureServiceCollectionExtensions
{
    public static IServiceCollection AddAtriumJwt(
        this IServiceCollection services,
        Action<AtriumJwtOptions> configure)
    {
        services.Configure(configure);
        return services;
    }

    public static IServiceCollection AddAtriumPermissionDefinitions(this IServiceCollection services)
        => services.AddSingleton<IPermissionDefinitionProvider, FixturePermissionDefinitionProvider>();

    sealed class FixturePermissionDefinitionProvider : IPermissionDefinitionProvider
    {
        public void Define(IPermissionDefinitionContext context)
        {
            var docs = context.GetOrAddGroup("Docs");
            docs.AddPermission("Docs.Write", "Write documents");
            docs.AddPermission("Docs.Delete", "Delete documents");
        }
    }
}
