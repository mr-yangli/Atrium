using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Motte.AspNetCore;
using Motte.AspNetCore.Http;
using Motte.AspNetCore.HttpApi;
using Motte.AspNetCore.Idempotency;
using Motte.Idempotency;
using Motte.AspNetCore.RateLimiting;
using Motte.Validation.DependencyInjection;
using Xunit;

namespace Motte.Core.Tests;

public sealed class MotteHttpResilienceTests
{
    [Fact]
    public async Task RateLimitedEndpoint_ReturnsStandard429EnvelopeAndRetryAfter()
    {
        await using var application = await StartApplicationAsync();
        using var client = CreateClient(application);

        using var firstResponse = await client.GetAsync("/api/limited");
        using var rejectedResponse = await client.GetAsync("/api/limited");

        Assert.Equal(System.Net.HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.TooManyRequests, rejectedResponse.StatusCode);
        Assert.NotNull(rejectedResponse.Headers.RetryAfter);
        using var error = await JsonDocument.ParseAsync(await rejectedResponse.Content.ReadAsStreamAsync());
        Assert.Equal("RateLimit.Exceeded", error.RootElement.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(error.RootElement.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task IdempotentEndpoint_ReplaysMatchingRequestAndConflictsOnDifferentBody()
    {
        await using var application = await StartApplicationAsync();
        using var client = CreateClient(application);

        using var firstResponse = await SendCreateAsync(client, "same-key", "Ada");
        var firstBody = await firstResponse.Content.ReadAsByteArrayAsync();
        using var replayResponse = await SendCreateAsync(client, "same-key", "Ada");
        var replayBody = await replayResponse.Content.ReadAsByteArrayAsync();
        using var conflictResponse = await SendCreateAsync(client, "same-key", "Grace");

        Assert.True(
            firstResponse.StatusCode == System.Net.HttpStatusCode.OK,
            Encoding.UTF8.GetString(firstBody));
        Assert.Equal(System.Net.HttpStatusCode.OK, replayResponse.StatusCode);
        Assert.Equal(firstBody, replayBody);
        Assert.Equal(1, application.Services.GetRequiredService<TestResilienceApplicationService>().InvocationCount);
        Assert.Equal(System.Net.HttpStatusCode.Conflict, conflictResponse.StatusCode);
        using var conflict = JsonDocument.Parse(await conflictResponse.Content.ReadAsStreamAsync());
        Assert.Equal("Idempotency.KeyConflict", conflict.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task IdempotentEndpoint_RequiresKeyAndReportsConcurrentProcessing()
    {
        await using var application = await StartApplicationAsync();
        using var client = CreateClient(application);

        using var missingKeyRequest = CreateCreateRequest(null, "Ada");
        using var missingKeyResponse = await client.SendAsync(missingKeyRequest);
        using var firstTaskRequest = CreateCreateRequest("busy-key", "Ada");
        var applicationService = application.Services.GetRequiredService<TestResilienceApplicationService>();
        var firstTask = client.SendAsync(firstTaskRequest);
        await applicationService.CreateStarted.WaitAsync(TimeSpan.FromSeconds(5));
        using var inProgressResponse = await SendCreateAsync(client, "busy-key", "Ada");
        using var firstResponse = await firstTask;

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, missingKeyResponse.StatusCode);
        using var missingKey = JsonDocument.Parse(await missingKeyResponse.Content.ReadAsStreamAsync());
        Assert.Equal("Idempotency.KeyRequired", missingKey.RootElement.GetProperty("code").GetString());
        Assert.True(
            inProgressResponse.StatusCode == System.Net.HttpStatusCode.Conflict,
            await inProgressResponse.Content.ReadAsStringAsync());
        using var inProgress = JsonDocument.Parse(await inProgressResponse.Content.ReadAsStreamAsync());
        Assert.Equal("Idempotency.InProgress", inProgress.RootElement.GetProperty("code").GetString());
        Assert.Equal(System.Net.HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal(1, application.Services.GetRequiredService<TestResilienceApplicationService>().InvocationCount);
    }

    [Fact]
    public async Task TypedHttpException_UsesUnifiedStatusAndErrorEnvelope()
    {
        await using var application = await StartApplicationAsync();
        using var client = CreateClient(application);

        using var response = await client.GetAsync("/api/conflict");

        Assert.Equal(System.Net.HttpStatusCode.Conflict, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal("Orders.Duplicate", document.RootElement.GetProperty("code").GetString());
        Assert.Equal("The order already exists.", document.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task IdempotentEndpoint_FailsClosedWhenStoreIsUnavailable()
    {
        await using var application = await StartApplicationAsync();
        using var client = CreateClient(application);
        application.Services.GetRequiredService<TestIdempotencyStore>().IsUnavailable = true;

        using var response = await SendCreateAsync(client, "store-outage", "Ada");

        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal("Idempotency.Unavailable", document.RootElement.GetProperty("code").GetString());
        Assert.Equal(0, application.Services.GetRequiredService<TestResilienceApplicationService>().InvocationCount);
    }

    [Fact]
    public async Task IdempotentEndpoint_EnforcesRequestAndResponseBodyLimits()
    {
        await using var application = await StartApplicationAsync(
            maxRequestBodyBytes: 8,
            maxResponseBodyBytes: 32);
        using var client = CreateClient(application);

        using var oversizedRequest = await SendCreateAsync(client, "large-request", "Ada");
        using var oversizedResponseRequest = new HttpRequestMessage(HttpMethod.Get, "/api/idempotent/large");
        oversizedResponseRequest.Headers.Add(MotteIdempotencyOptions.HeaderName, "large-response");
        using var oversizedResponse = await client.SendAsync(oversizedResponseRequest);
        using var retryRequest = new HttpRequestMessage(HttpMethod.Get, "/api/idempotent/large");
        retryRequest.Headers.Add(MotteIdempotencyOptions.HeaderName, "large-response");
        using var retryResponse = await client.SendAsync(retryRequest);

        Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, oversizedRequest.StatusCode);
        using var requestError = await JsonDocument.ParseAsync(await oversizedRequest.Content.ReadAsStreamAsync());
        Assert.Equal("Idempotency.RequestTooLarge", requestError.RootElement.GetProperty("code").GetString());
        Assert.Equal(System.Net.HttpStatusCode.InternalServerError, oversizedResponse.StatusCode);
        using var responseError = await JsonDocument.ParseAsync(await oversizedResponse.Content.ReadAsStreamAsync());
        Assert.Equal("Idempotency.ResponseTooLarge", responseError.RootElement.GetProperty("code").GetString());

        // Nothing was stored, so the claim is handed back rather than held for the lease: an over-limit
        // response is not a result, and keeping the key would answer this caller's next attempt with a
        // confusing 409 instead of the real "still too large". docs/architecture.md §7 states the release.
        Assert.Equal(System.Net.HttpStatusCode.InternalServerError, retryResponse.StatusCode);
        using var retryError = await JsonDocument.ParseAsync(await retryResponse.Content.ReadAsStreamAsync());
        Assert.Equal("Idempotency.ResponseTooLarge", retryError.RootElement.GetProperty("code").GetString());
        Assert.Equal(2, application.Services.GetRequiredService<TestResilienceApplicationService>().LargeInvocationCount);
    }

    private static async Task<WebApplication> StartApplicationAsync(
        long? maxRequestBodyBytes = null,
        long? maxResponseBodyBytes = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddExceptionHandler<MotteExceptionHandler>();
        builder.Services.AddMotteValidation();
        builder.Services.AddMotteFixedWindowRateLimitPolicy(
            "one-request",
            static _ => "test-client",
            permitLimit: 1,
            window: TimeSpan.FromMinutes(5));
        builder.Services.AddMotteIdempotency(options =>
        {
            if (maxRequestBodyBytes.HasValue)
            {
                options.MaxRequestBodyBytes = maxRequestBodyBytes.Value;
            }

            if (maxResponseBodyBytes.HasValue)
            {
                options.MaxResponseBodyBytes = maxResponseBodyBytes.Value;
            }
        });
        builder.Services.AddSingleton<TestIdempotencyStore>();
        builder.Services.AddSingleton<IMotteIdempotencyStore>(
            static services => services.GetRequiredService<TestIdempotencyStore>());
        builder.Services.AddSingleton<IMotteIdempotencyPartitionResolver, TestPartitionResolver>();
        builder.Services.AddSingleton<TestResilienceApplicationService>();
        builder.Services.AddSingleton<IResilienceApplicationService>(
            static services => services.GetRequiredService<TestResilienceApplicationService>());

        var application = builder.Build();
        application.UseMotteExceptionHandler();
        application.UseRouting();
        application.UseMotteRateLimiter();
        application.UseMotteIdempotency();
        application.UseMotteExceptionHandler();
        application.MapMotteCoreTestsApplicationEndpoints();
        await application.StartAsync();
        return application;
    }

    private static HttpClient CreateClient(WebApplication application)
    {
        var server = application.Services.GetRequiredService<IServer>();
        var address = server.Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return new HttpClient { BaseAddress = new Uri(address) };
    }

    private static Task<HttpResponseMessage> SendCreateAsync(HttpClient client, string key, string name)
        => client.SendAsync(CreateCreateRequest(key, name));

    private static HttpRequestMessage CreateCreateRequest(string? key, string name)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/idempotent")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new IdempotencyCreateRequest(name)),
                Encoding.UTF8,
                "application/json")
        };
        if (key is not null)
        {
            request.Headers.Add(MotteIdempotencyOptions.HeaderName, key);
        }

        return request;
    }
}

public interface IResilienceApplicationService : IApplicationService
{
    [MotteRateLimit("one-request")]
    [MotteRoute("GET", "/api/limited")]
    Task<string> GetLimitedAsync(CancellationToken cancellationToken);

    [MotteIdempotent]
    [MotteRoute("POST", "/api/idempotent")]
    Task<IdempotencyCreateResponse> CreateAsync(
        [FromBody] IdempotencyCreateRequest request,
        CancellationToken cancellationToken);

    [MotteIdempotent]
    [MotteRoute("GET", "/api/idempotent/large")]
    Task<string> GetLargeAsync(CancellationToken cancellationToken);

    [MotteRoute("GET", "/api/conflict")]
    Task<string> GetConflictAsync(CancellationToken cancellationToken);
}

public sealed class TestResilienceApplicationService : IResilienceApplicationService
{
    private int invocationCount;
    private int largeInvocationCount;
    private readonly TaskCompletionSource createStarted =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int InvocationCount => Volatile.Read(ref invocationCount);

    public int LargeInvocationCount => Volatile.Read(ref largeInvocationCount);

    public Task CreateStarted => createStarted.Task;

    public Task<string> GetLimitedAsync(CancellationToken cancellationToken)
        => Task.FromResult("allowed");

    public async Task<IdempotencyCreateResponse> CreateAsync(
        IdempotencyCreateRequest request,
        CancellationToken cancellationToken)
    {
        var invocation = Interlocked.Increment(ref invocationCount);
        createStarted.TrySetResult();
        await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        return new IdempotencyCreateResponse(request.Name, invocation);
    }

    public Task<string> GetLargeAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref largeInvocationCount);
        return Task.FromResult(new string('x', 64));
    }

    public Task<string> GetConflictAsync(CancellationToken cancellationToken)
        => throw new MotteHttpException(
            StatusCodes.Status409Conflict,
            "Orders.Duplicate",
            "The order already exists.");
}

public sealed record IdempotencyCreateRequest(string Name);

public sealed record IdempotencyCreateResponse(string Name, int Invocation);

public sealed class TestPartitionResolver : IMotteIdempotencyPartitionResolver
{
    public ValueTask<string> ResolvePartitionAsync(HttpContext httpContext, CancellationToken cancellationToken)
        => ValueTask.FromResult("test-user");
}

public sealed class TestIdempotencyStore : IMotteIdempotencyStore
{
    private readonly object sync = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);

    public bool IsUnavailable { get; set; }

    public ValueTask<MotteIdempotencyAcquisition> TryAcquireAsync(
        string partitionKey,
        string operation,
        string idempotencyKey,
        ReadOnlyMemory<byte> requestFingerprint,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsUnavailable)
        {
            throw new MotteIdempotencyStoreUnavailableException();
        }

        var key = ComposeKey(partitionKey, operation, idempotencyKey);
        lock (sync)
        {
            if (entries.TryGetValue(key, out var existing)
                && existing.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                entries.Remove(key);
                existing = null;
            }

            if (existing is null)
            {
                var leaseId = Guid.NewGuid().ToString("N");
                entries.Add(key, new Entry(requestFingerprint.ToArray(), leaseId, expiresAt));
                return ValueTask.FromResult(
                    new MotteIdempotencyAcquisition(MotteIdempotencyAcquisitionStatus.Acquired, leaseId));
            }

            if (!CryptographicOperations.FixedTimeEquals(
                    existing.Fingerprint,
                    requestFingerprint.Span))
            {
                return ValueTask.FromResult(
                    new MotteIdempotencyAcquisition(MotteIdempotencyAcquisitionStatus.Conflict));
            }

            if (existing.Response is not null)
            {
                return ValueTask.FromResult(
                    new MotteIdempotencyAcquisition(
                        MotteIdempotencyAcquisitionStatus.Replay,
                        Response: existing.Response));
            }

            return ValueTask.FromResult(
                new MotteIdempotencyAcquisition(
                    MotteIdempotencyAcquisitionStatus.InProgress,
                    RetryAfter: TimeSpan.FromSeconds(1)));
        }
    }

    public ValueTask ReleaseAsync(
        string partitionKey,
        string operation,
        string idempotencyKey,
        string leaseId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = ComposeKey(partitionKey, operation, idempotencyKey);
        lock (sync)
        {
            // Same rule as the real store: only the holder of the lease may drop it, so a losing retry
            // cannot clear the record of a request that is still running or already finished.
            if (entries.TryGetValue(key, out var entry)
                && entry.Response is null
                && string.Equals(entry.LeaseId, leaseId, StringComparison.Ordinal))
            {
                entries.Remove(key);
            }
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask CompleteAsync(
        string partitionKey,
        string operation,
        string idempotencyKey,
        string leaseId,
        MotteIdempotencyResponse response,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = ComposeKey(partitionKey, operation, idempotencyKey);
        lock (sync)
        {
            if (!entries.TryGetValue(key, out var entry)
                || !string.Equals(entry.LeaseId, leaseId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The idempotency lease is no longer valid.");
            }

            var headers = response.Headers.ToDictionary(
                static pair => pair.Key,
                static pair => pair.Value.ToArray(),
                StringComparer.OrdinalIgnoreCase);
            entry.Response = response with { Body = response.Body.ToArray(), Headers = headers };
            entry.ExpiresAt = expiresAt;
        }

        return ValueTask.CompletedTask;
    }

    private static string ComposeKey(string partitionKey, string operation, string idempotencyKey)
        => string.Concat(partitionKey, "\u001f", operation, "\u001f", idempotencyKey);

    private sealed class Entry(byte[] fingerprint, string leaseId, DateTimeOffset expiresAt)
    {
        public byte[] Fingerprint { get; } = fingerprint;

        public string LeaseId { get; } = leaseId;

        public DateTimeOffset ExpiresAt { get; set; } = expiresAt;

        public MotteIdempotencyResponse? Response { get; set; }
    }
}
