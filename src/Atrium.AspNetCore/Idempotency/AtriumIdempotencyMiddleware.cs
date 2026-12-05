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
using Atrium.AspNetCore.Http;
using Atrium.AspNetCore.HttpApi;
using Atrium.Idempotency;
using Atrium.Uow;

namespace Atrium.AspNetCore.Idempotency;

/// <summary>Provides bounded request fingerprinting and response replay for opted-in endpoints.</summary>
public sealed class AtriumIdempotencyMiddleware(
    RequestDelegate next,
    IOptions<AtriumIdempotencyOptions> options,
    TimeProvider timeProvider,
    ILogger<AtriumIdempotencyMiddleware> logger)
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

    private readonly AtriumIdempotencyOptions settings = options.Value;

    /// <summary>Processes requests only when endpoint metadata opts into idempotency.</summary>
    public async Task InvokeAsync(
        HttpContext context,
        IAtriumIdempotencyStore store,
        IAtriumIdempotencyPartitionResolver partitionResolver)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.GetEndpoint()?.Metadata.GetMetadata<AtriumIdempotentAttribute>() is null)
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
            AtriumIdempotencyAcquisition acquisition;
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
            catch (AtriumIdempotencyStoreUnavailableException exception)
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
                case AtriumIdempotencyAcquisitionStatus.Replay:
                    if (acquisition.Response is null)
                    {
                        throw new InvalidOperationException(
                            "The idempotency store returned a replay outcome without a response.");
                    }

                    await ReplayAsync(context, acquisition.Response).ConfigureAwait(false);
                    return;

                case AtriumIdempotencyAcquisitionStatus.InProgress:
                    await WriteConflictAsync(
                        context,
                        "Idempotency.InProgress",
                        "A request with this idempotency key is still being processed.",
                        acquisition.RetryAfter).ConfigureAwait(false);
                    return;

                case AtriumIdempotencyAcquisitionStatus.Conflict:
                    await WriteConflictAsync(
                        context,
                        "Idempotency.KeyConflict",
                        "This idempotency key was already used with a different request.").ConfigureAwait(false);
                    return;

                case AtriumIdempotencyAcquisitionStatus.Acquired:
                    if (string.IsNullOrWhiteSpace(acquisition.LeaseId))
                    {
                        throw new InvalidOperationException(
                            "The idempotency store returned an acquisition without a lease ID.");
                    }

                    // When a unit of work adapter is registered, the middleware owns the transaction:
                    // the endpoint enlists its writes via IAtriumUnitOfWorkManager.Current, the store
                    // enlists the completion record, and one commit settles both. Without an adapter
                    // the existing store semantics apply. An endpoint filter that already opened one
                    // is joined rather than duplicated, since a scope hosts a single unit of work.
                    var manager = context.RequestServices.GetService<IAtriumUnitOfWorkManager>();
                    IAtriumUnitOfWork? unitOfWork = null;
                    if (manager is not null && manager.Current is null)
                    {
                        unitOfWork = await manager.BeginAsync(cancellationToken: context.RequestAborted)
                            .ConfigureAwait(false);
                    }

                    Exception? endpointFailure = null;
                    try
                    {
                        await ExecuteAndStoreAsync(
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
                                && AtriumUnitOfWorkRejection.KeepsRecordedWork(context, endpointFailure))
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
    async Task CommitRefusalAsync(IAtriumUnitOfWork unitOfWork, HttpContext context)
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

    private async Task ExecuteAndStoreAsync(
        HttpContext context,
        string partitionKey,
        string operation,
        string idempotencyKey,
        string leaseId,
        IAtriumIdempotencyStore store,
        IAtriumUnitOfWork? unitOfWork)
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
                return;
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
                return;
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
                var storedResponse = new AtriumIdempotencyResponse(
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
                catch (AtriumIdempotencyStoreUnavailableException exception)
                {
                    logger.LogError(
                        exception,
                        "The idempotency store could not persist a completed response. TraceId: {TraceId}",
                        context.TraceIdentifier);
                    await WriteUnavailableAsync(context).ConfigureAwait(false);
                    return;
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
                        return;
                    }
                }

                SetContentLength(response, response.StatusCode, body.Length);
                responseBuffer.Position = 0;
                await responseBuffer.CopyToAsync(originalBody, context.RequestAborted).ConfigureAwait(false);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(body);
            }
        }
        catch (Exception exception)
        {
            // Nothing completed, so there is nothing to replay. Free the key rather than making the client
            // wait out a lease that no longer protects anything; the original exception is rethrown so the
            // failure a caller sees is the endpoint's, not the release's.
            await ReleaseQuietlyAsync(store, partitionKey, operation, idempotencyKey, leaseId, exception)
                .ConfigureAwait(false);
            throw;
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
        IAtriumIdempotencyStore store,
        string partitionKey,
        string operation,
        string idempotencyKey,
        string leaseId,
        Exception cause)
    {
        try
        {
            await store.ReleaseAsync(partitionKey, operation, idempotencyKey, leaseId, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception releaseFailure)
        {
            // The key stays claimed until the lease expires, which is the old behaviour and strictly better
            // than replacing the endpoint's exception with a storage error.
            logger.LogError(
                releaseFailure,
                "The idempotency claim could not be released after {Exception}. TraceId: {TraceId}",
                cause.GetType().Name,
                operation);
        }
    }

    private async Task ReplayAsync(HttpContext context, AtriumIdempotencyResponse storedResponse)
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
        response.Clear();
        response.StatusCode = storedResponse.StatusCode;
        response.ContentType = storedResponse.ContentType;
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
        var values = context.Request.Headers[AtriumIdempotencyOptions.HeaderName];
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
        await AtriumApiResponseWriter.WriteFailureAsync(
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
        => AtriumApiResponseWriter.WriteFailureAsync(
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
