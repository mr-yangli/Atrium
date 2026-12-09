using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Motte.AspNetCore.Http;
using Motte.AspNetCore.HttpApi;
using Motte.Idempotency;
using Motte.Uow;

namespace Motte.AspNetCore.Idempotency;

/// <summary>Provides bounded request fingerprinting and response replay for opted-in endpoints.</summary>
public sealed class MotteIdempotencyMiddleware(
    RequestDelegate next,
    IOptions<MotteIdempotencyOptions> options,
    TimeProvider timeProvider,
    ILogger<MotteIdempotencyMiddleware> logger)
{
    private static readonly string[] ReplayableHeaders =
    [
        "Cache-Control",
        "Content-Language",
        "ETag",
        "Last-Modified",
        "Location",
        "Retry-After",
        "Vary"
    ];

    private readonly MotteIdempotencyOptions settings = options.Value;

    /// <summary>Processes requests only when endpoint metadata opts into idempotency.</summary>
    public async Task InvokeAsync(
        HttpContext context,
        IMotteIdempotencyStore store,
        IMotteIdempotencyPartitionResolver partitionResolver)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.GetEndpoint()?.Metadata.GetMetadata<MotteIdempotentAttribute>() is null)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (!TryGetIdempotencyKey(context, out var idempotencyKey))
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status400BadRequest,
                "Idempotency.KeyRequired",
                "A valid Idempotency-Key header is required.").ConfigureAwait(false);
            return;
        }

        byte[] fingerprint;
        try
        {
            fingerprint = await ComputeFingerprintAsync(
                context,
                settings.MaxRequestBodyBytes,
                context.RequestAborted).ConfigureAwait(false);
        }
        catch (RequestBodyTooLargeException)
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status413PayloadTooLarge,
                "Idempotency.RequestTooLarge",
                "The request body exceeds the configured idempotency limit.").ConfigureAwait(false);
            return;
        }

        try
        {
            var partitionKey = await partitionResolver.ResolvePartitionAsync(
                context,
                context.RequestAborted).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(partitionKey))
            {
                throw new InvalidOperationException(
                    "The idempotency partition resolver returned an empty trusted partition key.");
            }
            if (partitionKey.Length > 256 || partitionKey.Any(char.IsControl))
            {
                throw new InvalidOperationException(
                    "The idempotency partition resolver returned a partition key outside supported bounds.");
            }

            var endpoint = context.GetEndpoint();
            var operation = endpoint?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName
                ?? endpoint?.DisplayName
                ?? context.Request.Method + " " + context.Request.PathBase + context.Request.Path;
            if (string.IsNullOrWhiteSpace(operation)
                || operation.Length > 512
                || operation.Any(char.IsControl))
            {
                throw new InvalidOperationException(
                    "The idempotent endpoint has no stable operation name within supported bounds.");
            }

            // The claim expires with the lease, not with the replay window: an interrupted request must
            // free the key quickly, while a completed response stays replayable for the retention period.
            var expiresAt = timeProvider.GetUtcNow() + settings.InProgressLease;
            MotteIdempotencyAcquisition acquisition;
            try
            {
                acquisition = await store.TryAcquireAsync(
                    partitionKey,
                    operation,
                    idempotencyKey,
                    fingerprint,
                    expiresAt,
                    context.RequestAborted).ConfigureAwait(false);
            }
            catch (MotteIdempotencyStoreUnavailableException exception)
            {
                logger.LogError(
                    exception,
                    "The idempotency store is unavailable. TraceId: {TraceId}",
                    context.TraceIdentifier);
                await WriteUnavailableAsync(context).ConfigureAwait(false);
                return;
            }

            switch (acquisition.Status)
            {
                case MotteIdempotencyAcquisitionStatus.Replay:
                    if (acquisition.Response is null)
                    {
                        throw new InvalidOperationException(
                            "The idempotency store returned a replay outcome without a response.");
                    }

                    await ReplayAsync(context, acquisition.Response).ConfigureAwait(false);
                    return;

                case MotteIdempotencyAcquisitionStatus.InProgress:
                    await WriteConflictAsync(
                        context,
                        "Idempotency.InProgress",
                        "A request with this idempotency key is still being processed.",
                        acquisition.RetryAfter).ConfigureAwait(false);
                    return;

                case MotteIdempotencyAcquisitionStatus.Conflict:
                    await WriteConflictAsync(
                        context,
                        "Idempotency.KeyConflict",
                        "This idempotency key was already used with a different request.").ConfigureAwait(false);
                    return;

                case MotteIdempotencyAcquisitionStatus.Acquired:
                    if (string.IsNullOrWhiteSpace(acquisition.LeaseId))
                    {
                        throw new InvalidOperationException(
                            "The idempotency store returned an acquisition without a lease ID.");
                    }

                    // When a unit of work adapter is registered, the middleware owns the transaction:
                    // the endpoint enlists its writes via IMotteUnitOfWorkManager.Current, the store
                    // enlists the completion record, and one commit settles both. Without an adapter
                    // the existing store semantics apply. An endpoint filter that already opened one
                    // is joined rather than duplicated, since a scope hosts a single unit of work.
                    var manager = context.RequestServices.GetService<IMotteUnitOfWorkManager>();
                    IMotteUnitOfWork? unitOfWork = null;
                    if (manager is not null && manager.Current is null)
                    {
                        // The boundary the endpoint declared, not the default: this middleware owns the
                        // transaction here, so reading the same rule the filter would is the only way an
                        // idempotent endpoint keeps its [MotteUnitOfWork] and Motte:HttpApi settings.
                        var httpApi = context.RequestServices
                            .GetService<IOptions<MotteHttpApiOptions>>()?.Value ?? new MotteHttpApiOptions();
                        unitOfWork = await manager.BeginAsync(
                            MotteUnitOfWorkRejection.ResolveBoundary(httpApi, context),
                            cancellationToken: context.RequestAborted).ConfigureAwait(false);
                    }

                    Exception? endpointFailure = null;
                    var claimHoldsResponse = false;
                    try
                    {
                        claimHoldsResponse = await ExecuteAndStoreAsync(
                            context,
                            partitionKey,
                            operation,
                            idempotencyKey,
                            acquisition.LeaseId,
                            store,
                            unitOfWork).ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        endpointFailure = exception;
                        throw;
                    }
                    finally
                    {
                        if (unitOfWork is { IsCompleted: false })
                        {
                            // The same rule the endpoint filter applies, because whichever of the two opened
                            // the boundary is the one that has to settle it. An endpoint that records a
                            // refusal on purpose keeps that record even here.
                            if (endpointFailure is not null
                                && MotteUnitOfWorkRejection.KeepsRecordedWork(context, endpointFailure))
                            {
                                await CommitRefusalAsync(unitOfWork, context).ConfigureAwait(false);
                            }
                            else
                            {
                                await unitOfWork.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                            }
                        }

                        if (unitOfWork is not null)
                        {
                            await unitOfWork.DisposeAsync().ConfigureAwait(false);
                        }

                        // Freed only after the boundary settled, never inside it: the claim row is written
                        // outside the unit of work on purpose, so a delete issued while that transaction is
                        // still open is discarded with it and the key stays claimed until the lease expires.
                        if (!claimHoldsResponse)
                        {
                            await ReleaseQuietlyAsync(
                                store,
                                context,
                                partitionKey,
                                operation,
                                idempotencyKey,
                                acquisition.LeaseId,
                                endpointFailure).ConfigureAwait(false);
                        }
                    }

                    return;

                default:
                    throw new InvalidOperationException(
                        $"The idempotency store returned an unknown acquisition status: {acquisition.Status}.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fingerprint);
        }
    }

    /// <summary>
    /// Commits what a refusal recorded, without letting a settlement problem replace the exception the
    /// caller is owed.
    /// </summary>
    async Task CommitRefusalAsync(IMotteUnitOfWork unitOfWork, HttpContext context)
    {
        try
        {
            await unitOfWork.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception settlementFailure)
        {
            logger.LogError(
                settlementFailure,
                "The unit of work of a refused idempotent request could not be committed. TraceId: {TraceId}",
                context.TraceIdentifier);
        }
    }

    /// <returns>Whether the claim now holds a replayable response; false means the caller must free the key.</returns>
    private async Task<bool> ExecuteAndStoreAsync(
        HttpContext context,
        string partitionKey,
        string operation,
        string idempotencyKey,
        string leaseId,
        IMotteIdempotencyStore store,
        IMotteUnitOfWork? unitOfWork)
    {
        var response = context.Response;
        var originalBody = response.Body;
        await using var responseBuffer = new LimitedMemoryStream(settings.MaxResponseBodyBytes);
        response.Body = responseBuffer;

        try
        {
            try
            {
                await next(context).ConfigureAwait(false);
            }
            catch (ResponseBodyTooLargeException exception)
            {
                logger.LogError(
                    exception,
                    "An idempotent endpoint exceeded the response-body limit. TraceId: {TraceId}",
                    context.TraceIdentifier);
                response.Body = originalBody;
                await WriteErrorAsync(
                    context,
                    StatusCodes.Status500InternalServerError,
                    "Idempotency.ResponseTooLarge",
                    "The endpoint response exceeds the configured idempotency limit.").ConfigureAwait(false);
                return false;
            }

            response.Body = originalBody;
            if (response.Headers.ContainsKey("Set-Cookie"))
            {
                logger.LogError(
                    "An idempotent endpoint attempted to set a cookie. TraceId: {TraceId}",
                    context.TraceIdentifier);
                await WriteErrorAsync(
                    context,
                    StatusCodes.Status500InternalServerError,
                    "Idempotency.UnsupportedResponse",
                    "The endpoint returned a response that cannot be replayed safely.").ConfigureAwait(false);
                return false;
            }

            if (responseBuffer.Length > settings.MaxResponseBodyBytes)
            {
                throw new InvalidOperationException("The bounded response stream exceeded its configured size.");
            }

            if (IsBodylessStatus(response.StatusCode))
            {
                if (responseBuffer.TryGetBuffer(out var bodylessBuffer))
                {
                    CryptographicOperations.ZeroMemory(bodylessBuffer.AsSpan());
                }

                responseBuffer.SetLength(0);
                response.ContentLength = null;
            }

            if (!responseBuffer.TryGetBuffer(out var buffer))
            {
                throw new InvalidOperationException("The idempotency response buffer is not accessible.");
            }

            var body = buffer.AsSpan(0, checked((int)responseBuffer.Length)).ToArray();
            try
            {
                // A server fault must not become the replayable answer. The exception handler sits inside
                // this middleware, so a broken endpoint does not reach here as an exception — it arrives as
                // the 5xx envelope that handler wrote. Storing it would strand the caller on a replayed
                // failure for the whole retention period, and committing the boundary would persist whatever
                // the endpoint wrote before it broke, which is exactly what an endpoint that did not ask for
                // CommitOnRejection refused. The response is still delivered; only the claim is freed.
                if (response.StatusCode >= StatusCodes.Status500InternalServerError)
                {
                    // Warning, not a second error: the handler that produced this envelope already logged
                    // the exception at error level. What this line adds is the consequence the caller cannot
                    // see — the write was rolled back and the key was given back.
                    logger.LogWarning(
                        "An idempotent endpoint failed with status {StatusCode}: the boundary was rolled back "
                        + "and the claim released, so the key can be retried. TraceId: {TraceId}",
                        response.StatusCode,
                        context.TraceIdentifier);
                    await WriteBufferedAsync(context, response, responseBuffer, originalBody, body).ConfigureAwait(false);
                    return false;
                }

                var storedResponse = new MotteIdempotencyResponse(
                    response.StatusCode,
                    IsBodylessStatus(response.StatusCode) ? null : response.ContentType,
                    body,
                    CaptureReplayableHeaders(response));

                try
                {
                    await store.CompleteAsync(
                        partitionKey,
                        operation,
                        idempotencyKey,
                        leaseId,
                        storedResponse,
                        timeProvider.GetUtcNow() + settings.RetentionPeriod,
                        context.RequestAborted).ConfigureAwait(false);
                }
                catch (MotteIdempotencyStoreUnavailableException exception)
                {
                    logger.LogError(
                        exception,
                        "The idempotency store could not persist a completed response. TraceId: {TraceId}",
                        context.TraceIdentifier);
                    await WriteUnavailableAsync(context).ConfigureAwait(false);
                    return false;
                }

                if (unitOfWork is not null)
                {
                    try
                    {
                        // The completion record is enlisted by the store; this commit also settles every
                        // business write the endpoint enlisted in the same ambient unit of work.
                        await unitOfWork.CommitAsync(context.RequestAborted).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException
                        || !context.RequestAborted.IsCancellationRequested)
                    {
                        logger.LogError(
                            exception,
                            "The idempotency unit of work could not be committed. TraceId: {TraceId}",
                            context.TraceIdentifier);
                        await WriteUnavailableAsync(context).ConfigureAwait(false);
                        return false;
                    }
                }

                await WriteBufferedAsync(context, response, responseBuffer, originalBody, body)
                    .ConfigureAwait(false);
                return true;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(body);
            }
        }
        finally
        {
            response.Body = originalBody;
            if (responseBuffer.TryGetBuffer(out var buffer))
            {
                CryptographicOperations.ZeroMemory(buffer.AsSpan());
            }
        }
    }

    async Task ReleaseQuietlyAsync(
        IMotteIdempotencyStore store,
        HttpContext context,
        string partitionKey,
        string operation,
        string idempotencyKey,
        string leaseId,
        Exception? cause)
    {
        try
        {
            await store.ReleaseAsync(partitionKey, operation, idempotencyKey, leaseId, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception releaseFailure)
        {
            // The key stays claimed until the lease expires, which is the old behaviour and strictly better
            // than replacing the caller's failure with a storage error.
            logger.LogError(
                releaseFailure,
                "The idempotency claim could not be released after {Cause}. TraceId: {TraceId}",
                cause?.GetType().Name ?? "an incomplete response",
                context.TraceIdentifier);
        }
    }

    /// <summary>Writes the buffered endpoint response to the caller without making it replayable.</summary>
    static async Task WriteBufferedAsync(
        HttpContext context,
        HttpResponse response,
        LimitedMemoryStream responseBuffer,
        Stream originalBody,
        byte[] body)
    {
        SetContentLength(response, response.StatusCode, body.Length);
        responseBuffer.Position = 0;
        await responseBuffer.CopyToAsync(originalBody, context.RequestAborted).ConfigureAwait(false);
    }

    private async Task ReplayAsync(HttpContext context, MotteIdempotencyResponse storedResponse)
    {
        if (storedResponse.StatusCode is < 100 or > 599
            || storedResponse.Body.Length > settings.MaxResponseBodyBytes
            || (IsBodylessStatus(storedResponse.StatusCode) && storedResponse.Body.Length > 0))
        {
            logger.LogError(
                "The idempotency store returned an invalid response snapshot. TraceId: {TraceId}",
                context.TraceIdentifier);
            await WriteUnavailableAsync(context).ConfigureAwait(false);
            return;
        }

        var response = context.Response;
        // A replay replaces the response, which would drop the correlation id this request's own pipeline
        // wrote — the value a caller quotes when it reports a replayed result, so it must survive the reset.
        var correlation = response.Headers[CorrelationPipelineContributor.HeaderName];
        response.Clear();
        response.StatusCode = storedResponse.StatusCode;
        response.ContentType = storedResponse.ContentType;
        if (!Microsoft.Extensions.Primitives.StringValues.IsNullOrEmpty(correlation))
        {
            response.Headers[CorrelationPipelineContributor.HeaderName] = correlation;
        }

        foreach (var header in storedResponse.Headers)
        {
            if (ReplayableHeaders.Contains(header.Key, StringComparer.OrdinalIgnoreCase))
            {
                response.Headers[header.Key] = header.Value;
            }
        }

        SetContentLength(response, storedResponse.StatusCode, storedResponse.Body.Length);
        if (!IsBodylessStatus(storedResponse.StatusCode))
        {
            await response.Body.WriteAsync(storedResponse.Body, context.RequestAborted).ConfigureAwait(false);
        }
    }

    private static IReadOnlyDictionary<string, string[]> CaptureReplayableHeaders(HttpResponse response)
    {
        var headers = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in ReplayableHeaders)
        {
            if (response.Headers.TryGetValue(name, out var value))
            {
                headers.Add(name, value.Select(static item => item ?? string.Empty).ToArray());
            }
        }

        return headers;
    }

    private static async ValueTask<byte[]> ComputeFingerprintAsync(
        HttpContext context,
        long maximumBodyBytes,
        CancellationToken cancellationToken)
    {
        var request = context.Request;
        if (request.ContentLength > maximumBodyBytes)
        {
            throw new RequestBodyTooLargeException();
        }

        request.EnableBuffering(bufferThreshold: (int)Math.Min(maximumBodyBytes, 30 * 1024));
        var body = request.Body;
        if (!body.CanSeek)
        {
            throw new InvalidOperationException("The request body could not be buffered for idempotency.");
        }

        var originalPosition = body.Position;
        var rentedBuffer = ArrayPool<byte>.Shared.Rent(8192);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            AppendString(hash, request.Method);
            AppendString(hash, request.PathBase.ToUriComponent());
            AppendString(hash, request.Path.ToUriComponent());
            AppendString(hash, request.QueryString.ToUriComponent());
            AppendString(hash, request.Host.Value);
            AppendString(hash, request.ContentType);
            AppendString(hash, request.Headers["Accept"].ToString());
            AppendString(hash, request.Headers["Accept-Encoding"].ToString());
            AppendString(hash, request.Headers["Accept-Language"].ToString());
            AppendString(hash, request.Headers["Content-Encoding"].ToString());

            long totalBytes = 0;
            while (true)
            {
                var bytesRead = await body.ReadAsync(
                    rentedBuffer.AsMemory(0, rentedBuffer.Length),
                    cancellationToken).ConfigureAwait(false);
                if (bytesRead == 0)
                {
                    break;
                }

                totalBytes += bytesRead;
                if (totalBytes > maximumBodyBytes)
                {
                    throw new RequestBodyTooLargeException();
                }

                hash.AppendData(rentedBuffer.AsSpan(0, bytesRead));
            }

            return hash.GetHashAndReset();
        }
        finally
        {
            body.Position = originalPosition;
            ArrayPool<byte>.Shared.Return(rentedBuffer, clearArray: true);
        }
    }

    private static void AppendString(IncrementalHash hash, string? value)
    {
        var bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        try
        {
            Span<byte> lengthPrefix = stackalloc byte[sizeof(int)];
            BinaryPrimitives.WriteInt32BigEndian(lengthPrefix, bytes.Length);
            hash.AppendData(lengthPrefix);
            hash.AppendData(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static bool IsBodylessStatus(int statusCode)
        => statusCode is StatusCodes.Status204NoContent
            or StatusCodes.Status205ResetContent
            or StatusCodes.Status304NotModified;

    private static void SetContentLength(HttpResponse response, int statusCode, long length)
    {
        response.ContentLength = IsBodylessStatus(statusCode) ? null : length;
    }

    private static bool TryGetIdempotencyKey(HttpContext context, out string key)
    {
        key = string.Empty;
        var values = context.Request.Headers[MotteIdempotencyOptions.HeaderName];
        if (values.Count != 1 || string.IsNullOrWhiteSpace(values[0]))
        {
            return false;
        }

        var value = values[0]!;
        if (value.Length is < 1 or > 255)
        {
            return false;
        }

        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.' or ':'))
            {
                return false;
            }
        }

        key = value;
        return true;
    }

    private static async Task WriteConflictAsync(
        HttpContext context,
        string code,
        string message,
        TimeSpan? retryAfter = null)
    {
        var retryAfterHeader = retryAfter.HasValue && retryAfter.Value > TimeSpan.Zero
            ? Math.Max(1L, (long)Math.Ceiling(retryAfter.Value.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture)
            : null;
        await MotteApiResponseWriter.WriteFailureAsync(
            context,
            StatusCodes.Status409Conflict,
            code,
            message,
            cancellationToken: context.RequestAborted,
            configureHeaders: retryAfterHeader is null
                ? null
                : headers => headers.RetryAfter = retryAfterHeader).ConfigureAwait(false);
    }

    private static Task WriteUnavailableAsync(HttpContext context)
        => WriteErrorAsync(
            context,
            StatusCodes.Status503ServiceUnavailable,
            "Idempotency.Unavailable",
            "Idempotent request processing is temporarily unavailable.");

    private static Task WriteErrorAsync(
        HttpContext context,
        int statusCode,
        string code,
        string message,
        Action<IHeaderDictionary>? configureHeaders = null)
        => MotteApiResponseWriter.WriteFailureAsync(
            context,
            statusCode,
            code,
            message,
            cancellationToken: context.RequestAborted,
            configureHeaders: configureHeaders);

    private sealed class RequestBodyTooLargeException : Exception;

    private sealed class ResponseBodyTooLargeException : Exception;

    private sealed class LimitedMemoryStream(long maximumLength) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            EnsureAvailable(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            EnsureAvailable(buffer.Length);
            base.Write(buffer);
        }

        public override void WriteByte(byte value)
        {
            EnsureAvailable(1);
            base.WriteByte(value);
        }

        public override Task WriteAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            EnsureAvailable(count);
            return base.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            EnsureAvailable(buffer.Length);
            return base.WriteAsync(buffer, cancellationToken);
        }

        public override void SetLength(long value)
        {
            if (value > maximumLength)
            {
                throw new ResponseBodyTooLargeException();
            }

            base.SetLength(value);
        }

        private void EnsureAvailable(int count)
        {
            if (count < 0 || Position > maximumLength - count)
            {
                throw new ResponseBodyTooLargeException();
            }
        }
    }
}
