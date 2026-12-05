using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Atrium.AspNetCore;
using Atrium.AspNetCore.Crypto;
using Atrium.AspNetCore.Crypto.DependencyInjection;
using Atrium.AspNetCore.Http;
using Atrium.AspNetCore.HttpApi;
using Atrium.AspNetCore.Scalar;
using Atrium.AspNetCore.Scalar.DependencyInjection;
using Atrium.Validation.DependencyInjection;
using Xunit;

namespace Atrium.Core.Tests;

public sealed class AtriumPayloadProtectionTests
{
    private static readonly byte[] Key = Enumerable.Range(0, 32).Select(static value => (byte)value).ToArray();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static int documentTransformCount;

    [Fact]
    public async Task ProtectedEndpoint_DecryptsRequestAndEncryptsSuccessAndValidationResponses()
    {
        await using var application = await StartApplicationAsync();
        using var client = CreateClient(application);
        var path = "/api/protected";

        using var request = CreateProtectedRequest(path, new ProtectedRequest("Ada"));
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var encryptedResponse = await JsonSerializer.DeserializeAsync<AtriumPayloadProtectionEnvelope>(
            await response.Content.ReadAsStreamAsync(),
            JsonOptions);
        Assert.NotNull(encryptedResponse);
        var successBody = DecryptResponse(encryptedResponse, response.StatusCode, path);
        using var successDocument = JsonDocument.Parse(successBody);
        Assert.Equal("Ada", successDocument.RootElement.GetProperty("data").GetProperty("name").GetString());

        using var invalidRequest = CreateProtectedRequest(path, new ProtectedRequest(""));
        using var invalidResponse = await client.SendAsync(invalidRequest);
        Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);
        var encryptedError = await JsonSerializer.DeserializeAsync<AtriumPayloadProtectionEnvelope>(
            await invalidResponse.Content.ReadAsStreamAsync(),
            JsonOptions);
        Assert.NotNull(encryptedError);
        var errorBody = DecryptResponse(encryptedError, invalidResponse.StatusCode, path);
        using var errorDocument = JsonDocument.Parse(errorBody);
        Assert.Equal("ValidationFailed", errorDocument.RootElement.GetProperty("code").GetString());

        using var plainRequest = new HttpRequestMessage(HttpMethod.Post, "/api/plain")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new ProtectedRequest("Grace"), JsonOptions),
                Encoding.UTF8,
                "application/json")
        };
        using var plainResponse = await client.SendAsync(plainRequest);
        Assert.Equal(HttpStatusCode.OK, plainResponse.StatusCode);
        using var plainDocument = await JsonDocument.ParseAsync(await plainResponse.Content.ReadAsStreamAsync());
        Assert.Equal("Grace", plainDocument.RootElement.GetProperty("data").GetProperty("name").GetString());
    }

    [Fact]
    public async Task ProtectedEndpoint_RejectsTamperingAndReplaysWithoutConsumingInvalidRequestId()
    {
        await using var application = await StartApplicationAsync();
        using var client = CreateClient(application);
        var path = "/api/protected";
        var protectedEnvelope = CreateEnvelope(path, new ProtectedRequest("Ada"));
        var tag = protectedEnvelope.Tag.ToCharArray();
        tag[0] = tag[0] == 'A' ? 'B' : 'A';
        var tamperedEnvelope = protectedEnvelope with { Tag = new string(tag) };

        using (var tamperedRequest = CreateRequest(path, tamperedEnvelope))
        using (var tamperedResponse = await client.SendAsync(tamperedRequest))
        {
            Assert.Equal(HttpStatusCode.BadRequest, tamperedResponse.StatusCode);
            Assert.Equal(
                "PayloadProtection.Invalid",
                await ReadErrorCodeAsync(tamperedResponse));
        }

        using (var validRequest = CreateRequest(path, protectedEnvelope))
        using (var validResponse = await client.SendAsync(validRequest))
        {
            Assert.Equal(HttpStatusCode.OK, validResponse.StatusCode);
        }

        using var replayRequest = CreateRequest(path, protectedEnvelope);
        using var replayResponse = await client.SendAsync(replayRequest);
        Assert.Equal(HttpStatusCode.BadRequest, replayResponse.StatusCode);
        Assert.Equal("PayloadProtection.Invalid", await ReadErrorCodeAsync(replayResponse));
    }

    [Fact]
    public async Task ProtectedEndpoint_UsesTheRegisteredClockForRequestAndResponse()
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2035, 1, 2, 3, 4, 5, TimeSpan.Zero));
        await using var application = await StartApplicationAsync(timeProvider: clock);
        using var client = CreateClient(application);
        var path = "/api/protected";
        var envelope = CreateEnvelope(
            path,
            new ProtectedRequest("Ada"),
            clock.GetUtcNow().ToUnixTimeSeconds());

        using var request = CreateRequest(path, envelope);
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var encrypted = await JsonSerializer.DeserializeAsync<AtriumPayloadProtectionEnvelope>(
            await response.Content.ReadAsStreamAsync(),
            JsonOptions);
        Assert.NotNull(encrypted);
        Assert.Equal(clock.GetUtcNow().ToUnixTimeSeconds(), encrypted.IssuedAt);
    }

    [Fact]
    public async Task ProtectedEndpoint_RejectsRequestsAboveConfiguredWireLimit()
    {
        await using var application = await StartApplicationAsync(maxPayloadBytes: 64);
        using var client = CreateClient(application);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/protected")
        {
            Content = new StringContent(new string('x', 5000), Encoding.UTF8, "application/json")
        };

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("PayloadProtection.TooLarge", await ReadErrorCodeAsync(response));
    }

    [Fact]
    public async Task ProtectedEndpoint_RejectsExpiredRequestsBeforeDecryption()
    {
        await using var application = await StartApplicationAsync();
        using var client = CreateClient(application);
        var path = "/api/protected";
        var expiredEnvelope = CreateEnvelope(
            path,
            new ProtectedRequest("Ada"),
            DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds());

        using var request = CreateRequest(path, expiredEnvelope);
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("PayloadProtection.Invalid", await ReadErrorCodeAsync(response));
    }

    [Fact]
    public async Task ProtectedEndpoint_FailsClosedWhenReplayStoreIsUnavailable()
    {
        await using var application = await StartApplicationAsync(
            replayStore: new UnavailablePayloadReplayStore());
        using var client = CreateClient(application);
        using var request = CreateProtectedRequest(
            "/api/protected",
            new ProtectedRequest("Ada"));

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("PayloadProtection.Unavailable", await ReadErrorCodeAsync(response));
    }

    [Fact]
    public async Task OpenApiDocument_AggregatesGeneratedEndpointsAndScalarServesTheReference()
    {
        await using var application = await StartApplicationAsync();
        using var client = CreateClient(application);

        using var documentResponse = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, documentResponse.StatusCode);
        using var document = await JsonDocument.ParseAsync(
            await documentResponse.Content.ReadAsStreamAsync());
        var protectedOperation = document.RootElement
            .GetProperty("paths")
            .GetProperty("/api/protected")
            .GetProperty("post");
        Assert.Equal(
            "Protected payload",
            protectedOperation.GetProperty("summary").GetString());
        Assert.Equal(
            "Payload security",
            protectedOperation.GetProperty("tags")[0].GetString());
        Assert.True(protectedOperation.TryGetProperty("requestBody", out _));
        var responses = protectedOperation.GetProperty("responses");
        Assert.True(responses.TryGetProperty("200", out _));
        Assert.True(responses.TryGetProperty("400", out _));
        Assert.True(Volatile.Read(ref documentTransformCount) > 0);
        Assert.True(
            document.RootElement.GetProperty("paths").TryGetProperty("/api/plain", out var plainPath));
        Assert.Equal(
            "ProtectedPayload",
            plainPath.GetProperty("post").GetProperty("tags")[0].GetString());

        using var scalarResponse = await client.GetAsync("/scalar");
        Assert.Equal(HttpStatusCode.OK, scalarResponse.StatusCode);
        Assert.StartsWith(
            "text/html",
            scalarResponse.Content.Headers.ContentType?.ToString(),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProtectedEndpoint_PassesThroughForbiddenResponsesWithoutEncryptingThem()
    {
        await using var application = await StartApplicationAsync();
        using var client = CreateClient(application);
        const string path = "/api/forbidden";
        using var request = CreateProtectedRequest(path, new ProtectedRequest("Ada"));

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal("Ada", document.RootElement.GetProperty("data").GetProperty("name").GetString());
    }

    private static async Task<WebApplication> StartApplicationAsync(
        int maxPayloadBytes = 1024 * 1024,
        IAtriumPayloadReplayStore? replayStore = null,
        TimeProvider? timeProvider = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(timeProvider ?? TimeProvider.System);
        builder.Services.AddAtriumValidation();
        builder.Services.AddExceptionHandler<AtriumExceptionHandler>();
        builder.Services.AddAtriumPayloadProtection(options => options.MaxPayloadBytes = maxPayloadBytes);
        builder.Services.AddAtriumOpenApi();
        builder.Services.AddAtriumOpenApiDocumentTransformer<TestOpenApiDocumentTransformer>();
        builder.Services.AddSingleton<IAtriumPayloadKeyProvider>(new TestPayloadKeyProvider(Key));
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton<IAtriumPayloadReplayStore>(
            replayStore ?? new TestPayloadReplayStore());
        builder.Services.AddSingleton<IProtectedPayloadApplicationService, ProtectedPayloadService>();

        var application = builder.Build();
        application.UseAtriumExceptionHandler();
        application.UseRouting();
        application.UseAtriumPayloadProtection();
        application.UseAtriumExceptionHandler();
        application.MapAtriumCoreTestsApplicationEndpoints();
        application.MapAtriumOpenApi();
        await application.StartAsync();
        return application;
    }

    private static HttpClient CreateClient(WebApplication application)
    {
        var server = application.Services.GetRequiredService<IServer>();
        var address = server.Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return new HttpClient { BaseAddress = new Uri(address) };
    }

    private static HttpRequestMessage CreateProtectedRequest(string path, ProtectedRequest payload)
        => CreateRequest(path, CreateEnvelope(path, payload));

    private static HttpRequestMessage CreateRequest(
        string path,
        AtriumPayloadProtectionEnvelope envelope)
        => new(HttpMethod.Post, path)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(envelope, JsonOptions),
                Encoding.UTF8,
                AtriumPayloadProtectionProtocol.MediaType)
        };

    private static AtriumPayloadProtectionEnvelope CreateEnvelope(
        string path,
        ProtectedRequest payload,
        long? issuedAt = null)
    {
        var requestId = Guid.NewGuid().ToString("N");
        var envelopeIssuedAt = issuedAt ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var nonce = RandomNumberGenerator.GetBytes(AtriumPayloadProtectionProtocol.NonceSize);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[AtriumPayloadProtectionProtocol.TagSize];
        var associatedData = AtriumPayloadProtectionProtocol.CreateAssociatedData(
            isResponse: false,
            "POST",
            path,
            "test-key",
            requestId,
            envelopeIssuedAt,
            statusCode: 0);

        using (var aes = new AesGcm(Key, AtriumPayloadProtectionProtocol.TagSize))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
        }

        CryptographicOperations.ZeroMemory(plaintext);
        return new AtriumPayloadProtectionEnvelope(
            AtriumPayloadProtectionProtocol.CurrentVersion,
            "test-key",
            requestId,
            envelopeIssuedAt,
            Convert.ToBase64String(nonce),
            Convert.ToBase64String(ciphertext),
            Convert.ToBase64String(tag));
    }

    private static byte[] DecryptResponse(
        AtriumPayloadProtectionEnvelope envelope,
        HttpStatusCode statusCode,
        string path)
    {
        var nonce = Convert.FromBase64String(envelope.Nonce);
        var ciphertext = Convert.FromBase64String(envelope.Ciphertext);
        var tag = Convert.FromBase64String(envelope.Tag);
        var plaintext = new byte[ciphertext.Length];
        var associatedData = AtriumPayloadProtectionProtocol.CreateAssociatedData(
            isResponse: true,
            "POST",
            path,
            envelope.KeyId,
            envelope.RequestId,
            envelope.IssuedAt,
            (int)statusCode);

        using (var aes = new AesGcm(Key, AtriumPayloadProtectionProtocol.TagSize))
        {
            aes.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);
        }

        return plaintext;
    }

    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return document.RootElement.GetProperty("code").GetString();
    }

    public sealed class ProtectedPayloadService : IProtectedPayloadApplicationService
    {
        public Task<ProtectedResponse> EchoAsync(
            ProtectedRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new ProtectedResponse(request.Name));
        }

        public Task<ProtectedResponse> EchoPlainAsync(
            ProtectedRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new ProtectedResponse(request.Name));
        }

        public Task<ProtectedResponse> EchoForbiddenAsync(
            IHttpContextAccessor httpContextAccessor,
            ProtectedRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            httpContextAccessor.HttpContext!.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.FromResult(new ProtectedResponse(request.Name));
        }
    }

    public interface IProtectedPayloadApplicationService : IApplicationService
    {
        [AtriumPayloadProtection]
        [AtriumApiOperation("Payload security", "Protected payload")]
        [AtriumRoute("POST", "/api/protected")]
        Task<ProtectedResponse> EchoAsync(
            [FromBody] ProtectedRequest request,
            CancellationToken cancellationToken);

        [AtriumRoute("POST", "/api/plain")]
        Task<ProtectedResponse> EchoPlainAsync(
            [FromBody] ProtectedRequest request,
            CancellationToken cancellationToken);

        [AtriumPayloadProtection]
        [AtriumRoute("POST", "/api/forbidden")]
        Task<ProtectedResponse> EchoForbiddenAsync(
            [FromServices] IHttpContextAccessor httpContextAccessor,
            [FromBody] ProtectedRequest request,
            CancellationToken cancellationToken);
    }

    public sealed record ProtectedRequest([property: Required] string? Name);

    public sealed record ProtectedResponse(string? Name);

    private sealed class TestPayloadKeyProvider(byte[] key) : IAtriumPayloadKeyProvider
    {
        public ValueTask<ReadOnlyMemory<byte>?> GetKeyAsync(
            string keyId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlyMemory<byte>? value = keyId == "test-key" ? key : null;
            return ValueTask.FromResult(value);
        }
    }

    private sealed class TestPayloadReplayStore : IAtriumPayloadReplayStore
    {
        private readonly ConcurrentDictionary<string, DateTimeOffset> entries = new(StringComparer.Ordinal);

        public ValueTask<bool> TryRegisterAsync(
            string replayKey,
            DateTimeOffset expiresAt,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = DateTimeOffset.UtcNow;
            while (true)
            {
                if (entries.TryAdd(replayKey, expiresAt))
                {
                    return ValueTask.FromResult(true);
                }

                if (!entries.TryGetValue(replayKey, out var existingExpiry) || existingExpiry > now)
                {
                    return ValueTask.FromResult(false);
                }

                if (entries.TryUpdate(replayKey, expiresAt, existingExpiry))
                {
                    return ValueTask.FromResult(true);
                }
            }
        }
    }

    private sealed class UnavailablePayloadReplayStore : IAtriumPayloadReplayStore
    {
        public ValueTask<bool> TryRegisterAsync(
            string replayKey,
            DateTimeOffset expiresAt,
            CancellationToken cancellationToken = default)
            => ValueTask.FromException<bool>(new AtriumPayloadProtectionUnavailableException());
    }

    public sealed class TestOpenApiDocumentTransformer : IOpenApiDocumentTransformer
    {
        public Task TransformAsync(
            OpenApiDocument document,
            OpenApiDocumentTransformerContext context,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref documentTransformCount);
            return Task.CompletedTask;
        }
    }
}
