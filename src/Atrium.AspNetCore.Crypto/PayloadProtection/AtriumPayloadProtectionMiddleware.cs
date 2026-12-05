using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Atrium.AspNetCore.Http;
using Atrium.AspNetCore.HttpApi;

namespace Atrium.AspNetCore.Crypto;

/// <summary>Decrypts and encrypts JSON payloads for explicitly marked endpoints.</summary>
public sealed class AtriumPayloadProtectionMiddleware(
    RequestDelegate next,
    IAtriumPayloadKeyProvider keyProvider,
    IAtriumPayloadReplayStore replayStore,
    IOptions<AtriumPayloadProtectionOptions> options,
    ILogger<AtriumPayloadProtectionMiddleware> logger,
    TimeProvider timeProvider)
{
    /// <summary>Creates the middleware using the system clock.</summary>
    public AtriumPayloadProtectionMiddleware(
        RequestDelegate next,
        IAtriumPayloadKeyProvider keyProvider,
        IAtriumPayloadReplayStore replayStore,
        IOptions<AtriumPayloadProtectionOptions> options,
        ILogger<AtriumPayloadProtectionMiddleware> logger)
        : this(next, keyProvider, replayStore, options, logger, TimeProvider.System)
    {
    }

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 8
    };

    private readonly AtriumPayloadProtectionOptions settings = options.Value;
    private readonly long maximumWireBytes = (long)options.Value.MaxPayloadBytes * 2 + 4096;

    /// <summary>Processes the request and response when endpoint metadata opts into payload protection.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.GetEndpoint()?.Metadata.GetMetadata<AtriumPayloadProtectionAttribute>() is null)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var cancellationToken = context.RequestAborted;
        byte[]? envelopeBytes = null;
        byte[]? key = null;
        byte[]? plaintext = null;

        try
        {
            var requestMediaType = context.Request.ContentType?.Split(';', 2)[0].Trim();
            if (!string.Equals(
                    requestMediaType,
                    AtriumPayloadProtectionProtocol.MediaType,
                    StringComparison.OrdinalIgnoreCase))
            {
                await WriteInvalidRequestAsync(context, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (context.Request.ContentLength > maximumWireBytes)
            {
                await WriteErrorAsync(
                    context,
                    StatusCodes.Status413PayloadTooLarge,
                    "PayloadProtection.TooLarge",
                    "The encrypted request exceeds the configured size limit.",
                    cancellationToken).ConfigureAwait(false);
                return;
            }

            try
            {
                envelopeBytes = await ReadBoundedAsync(
                    context.Request.Body,
                    maximumWireBytes,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (PayloadTooLargeException)
            {
                await WriteErrorAsync(
                    context,
                    StatusCodes.Status413PayloadTooLarge,
                    "PayloadProtection.TooLarge",
                    "The encrypted request exceeds the configured size limit.",
                    cancellationToken).ConfigureAwait(false);
                return;
            }

            AtriumPayloadProtectionEnvelope? envelope;
            try
            {
                envelope = JsonSerializer.Deserialize<AtriumPayloadProtectionEnvelope>(
                    envelopeBytes,
                    SerializerOptions);
            }
            catch (JsonException)
            {
                await WriteInvalidRequestAsync(context, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (envelope is null || !IsValidEnvelope(envelope))
            {
                await WriteInvalidRequestAsync(context, cancellationToken).ConfigureAwait(false);
                return;
            }

            var now = timeProvider.GetUtcNow();
            var nowSeconds = now.ToUnixTimeSeconds();
            var allowedSkewSeconds = (long)Math.Ceiling(settings.AllowedClockSkew.TotalSeconds);
            if (envelope.IssuedAt < nowSeconds - allowedSkewSeconds
                || envelope.IssuedAt > nowSeconds + allowedSkewSeconds)
            {
                await WriteInvalidRequestAsync(context, cancellationToken).ConfigureAwait(false);
                return;
            }

            byte[] nonce;
            byte[] ciphertext;
            byte[] tag;
            try
            {
                nonce = Convert.FromBase64String(envelope.Nonce);
                ciphertext = Convert.FromBase64String(envelope.Ciphertext);
                tag = Convert.FromBase64String(envelope.Tag);
            }
            catch (FormatException)
            {
                await WriteInvalidRequestAsync(context, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (nonce.Length != AtriumPayloadProtectionProtocol.NonceSize
                || tag.Length != AtriumPayloadProtectionProtocol.TagSize
                || ciphertext.Length > settings.MaxPayloadBytes)
            {
                await WriteInvalidRequestAsync(context, cancellationToken).ConfigureAwait(false);
                return;
            }

            ReadOnlyMemory<byte>? providedKey;
            try
            {
                providedKey = await keyProvider.GetKeyAsync(envelope.KeyId, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (AtriumPayloadProtectionUnavailableException)
            {
                logger.LogError("The payload-protection key provider is unavailable.");
                await WriteUnavailableAsync(context, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (providedKey is null)
            {
                await WriteInvalidRequestAsync(context, cancellationToken).ConfigureAwait(false);
                return;
            }

            key = providedKey.Value.ToArray();
            if (key.Length is not (16 or 24 or 32))
            {
                logger.LogError("The payload-protection key provider returned an unsupported key size.");
                await WriteUnavailableAsync(context, cancellationToken).ConfigureAwait(false);
                return;
            }

            plaintext = new byte[ciphertext.Length];
            var requestPathAndQuery = GetEscapedPathAndQuery(context);
            var requestAssociatedData = AtriumPayloadProtectionProtocol.CreateAssociatedData(
                isResponse: false,
                context.Request.Method,
                requestPathAndQuery,
                envelope.KeyId,
                envelope.RequestId,
                envelope.IssuedAt,
                statusCode: 0);

            try
            {
                using var aes = new AesGcm(key, AtriumPayloadProtectionProtocol.TagSize);
                aes.Decrypt(nonce, ciphertext, tag, plaintext, requestAssociatedData);
            }
            catch (CryptographicException)
            {
                CryptographicOperations.ZeroMemory(plaintext);
                plaintext = null;
                await WriteInvalidRequestAsync(context, cancellationToken).ConfigureAwait(false);
                return;
            }

            var replayKey = envelope.KeyId + ":" + envelope.RequestId;
            var replayExpiresAt = DateTimeOffset.FromUnixTimeSeconds(
                envelope.IssuedAt + allowedSkewSeconds + 1);
            bool requestRegistered;
            try
            {
                requestRegistered = await replayStore.TryRegisterAsync(
                    replayKey,
                    replayExpiresAt,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (AtriumPayloadProtectionUnavailableException)
            {
                logger.LogError("The payload-protection replay store is unavailable.");
                await WriteUnavailableAsync(context, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (!requestRegistered)
            {
                CryptographicOperations.ZeroMemory(plaintext);
                plaintext = null;
                await WriteInvalidRequestAsync(context, cancellationToken).ConfigureAwait(false);
                return;
            }

            await InvokeWithDecryptedBodyAsync(
                context,
                envelope,
                key,
                plaintext,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (envelopeBytes is not null)
            {
                CryptographicOperations.ZeroMemory(envelopeBytes);
            }

            if (key is not null)
            {
                CryptographicOperations.ZeroMemory(key);
            }

            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
    }

    private async Task InvokeWithDecryptedBodyAsync(
        HttpContext context,
        AtriumPayloadProtectionEnvelope envelope,
        byte[] key,
        byte[] plaintext,
        CancellationToken cancellationToken)
    {
        var request = context.Request;
        var originalRequestBody = request.Body;
        var originalContentLength = request.ContentLength;
        var originalContentType = request.ContentType;
        using var decryptedBody = new MemoryStream(plaintext, writable: false);
        request.Body = decryptedBody;
        request.ContentLength = plaintext.Length;
        request.ContentType = AtriumPayloadProtectionProtocol.MediaType;

        try
        {
            await InvokeWithCapturedResponseAsync(
                context,
                envelope,
                key,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            request.Body = originalRequestBody;
            request.ContentLength = originalContentLength;
            request.ContentType = originalContentType;
        }
    }

    private async Task InvokeWithCapturedResponseAsync(
        HttpContext context,
        AtriumPayloadProtectionEnvelope requestEnvelope,
        byte[] key,
        CancellationToken cancellationToken)
    {
        var response = context.Response;
        var originalResponseBody = response.Body;
        await using var responseBuffer = new LimitedMemoryStream(settings.MaxPayloadBytes);
        response.Body = responseBuffer;

        try
        {
            try
            {
                await next(context).ConfigureAwait(false);
            }
            finally
            {
                response.Body = originalResponseBody;
            }

            if (response.StatusCode is StatusCodes.Status204NoContent
                or StatusCodes.Status205ResetContent
                or StatusCodes.Status304NotModified
                or StatusCodes.Status401Unauthorized
                or StatusCodes.Status403Forbidden
                || responseBuffer.Length == 0)
            {
                if (response.StatusCode is StatusCodes.Status204NoContent
                    or StatusCodes.Status205ResetContent
                    or StatusCodes.Status304NotModified)
                {
                    response.ContentLength = null;
                    return;
                }

                response.ContentLength = responseBuffer.Length;
                responseBuffer.Position = 0;
                await responseBuffer.CopyToAsync(originalResponseBody, cancellationToken).ConfigureAwait(false);
                return;
            }

            var responseMediaType = response.ContentType?.Split(';', 2)[0].Trim();
            if (!string.Equals(
                    responseMediaType,
                    AtriumPayloadProtectionProtocol.MediaType,
                    StringComparison.OrdinalIgnoreCase)
                || response.Headers.ContainsKey("Content-Encoding"))
            {
                logger.LogError("A protected endpoint produced a non-JSON or pre-encoded response.");
                await WriteUnavailableAsync(context, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (!responseBuffer.TryGetBuffer(out var plaintextBuffer))
            {
                throw new InvalidOperationException("The response buffer is not accessible for encryption.");
            }

            var plaintextLength = checked((int)responseBuffer.Length);
            var responseNonce = RandomNumberGenerator.GetBytes(AtriumPayloadProtectionProtocol.NonceSize);
            var ciphertext = new byte[plaintextLength];
            var tag = new byte[AtriumPayloadProtectionProtocol.TagSize];
            var issuedAt = timeProvider.GetUtcNow().ToUnixTimeSeconds();
            var associatedData = AtriumPayloadProtectionProtocol.CreateAssociatedData(
                isResponse: true,
                context.Request.Method,
                GetEscapedPathAndQuery(context),
                requestEnvelope.KeyId,
                requestEnvelope.RequestId,
                issuedAt,
                response.StatusCode);

            using (var aes = new AesGcm(key, AtriumPayloadProtectionProtocol.TagSize))
            {
                aes.Encrypt(
                    responseNonce,
                    plaintextBuffer.AsSpan(0, plaintextLength),
                    ciphertext,
                    tag,
                    associatedData);
            }

            var responseEnvelope = new AtriumPayloadProtectionEnvelope(
                AtriumPayloadProtectionProtocol.CurrentVersion,
                requestEnvelope.KeyId,
                requestEnvelope.RequestId,
                issuedAt,
                Convert.ToBase64String(responseNonce),
                Convert.ToBase64String(ciphertext),
                Convert.ToBase64String(tag));
            var responseBytes = JsonSerializer.SerializeToUtf8Bytes(responseEnvelope, SerializerOptions);

            response.ContentType = AtriumPayloadProtectionProtocol.MediaType;
            response.ContentLength = responseBytes.Length;
            response.Headers.CacheControl = "no-store";
            response.Headers.Remove("Content-MD5");
            response.Headers.Remove("ETag");
            try
            {
                await originalResponseBody.WriteAsync(responseBytes, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(responseBytes);
            }
        }
        finally
        {
            if (responseBuffer.TryGetBuffer(out var plaintextBuffer))
            {
                CryptographicOperations.ZeroMemory(plaintextBuffer.AsSpan());
            }
        }
    }

    private bool IsValidEnvelope(AtriumPayloadProtectionEnvelope? envelope)
        => envelope is
        {
            Version: AtriumPayloadProtectionProtocol.CurrentVersion,
            KeyId.Length: > 0 and <= 128,
            RequestId.Length: 32,
            Nonce.Length: > 0 and <= 32,
            Ciphertext.Length: > 0,
            Tag.Length: > 0 and <= 32
        }
            && envelope.KeyId.All(static character =>
                char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-')
            && Guid.TryParseExact(envelope.RequestId, "N", out _);

    private static string GetEscapedPathAndQuery(HttpContext context)
        => context.Request.PathBase.ToUriComponent()
            + context.Request.Path.ToUriComponent()
            + context.Request.QueryString.ToUriComponent();

    private static async ValueTask<byte[]> ReadBoundedAsync(
        Stream source,
        long maximumBytes,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var rentedBuffer = ArrayPool<byte>.Shared.Rent(8192);
        long totalBytes = 0;
        try
        {
            while (true)
            {
                var bytesRead = await source.ReadAsync(
                    rentedBuffer.AsMemory(0, rentedBuffer.Length),
                    cancellationToken).ConfigureAwait(false);
                if (bytesRead == 0)
                {
                    return buffer.ToArray();
                }

                if (totalBytes + bytesRead > maximumBytes)
                {
                    throw new PayloadTooLargeException();
                }

                totalBytes += bytesRead;
                buffer.Write(rentedBuffer, 0, bytesRead);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rentedBuffer, clearArray: true);
        }
    }

    private static async Task WriteInvalidRequestAsync(
        HttpContext context,
        CancellationToken cancellationToken)
        => await WriteErrorAsync(
            context,
            StatusCodes.Status400BadRequest,
            "PayloadProtection.Invalid",
            "The encrypted request is invalid.",
            cancellationToken).ConfigureAwait(false);

    private static async Task WriteUnavailableAsync(
        HttpContext context,
        CancellationToken cancellationToken)
        => await WriteErrorAsync(
            context,
            StatusCodes.Status503ServiceUnavailable,
            "PayloadProtection.Unavailable",
            "Payload protection is temporarily unavailable.",
            cancellationToken).ConfigureAwait(false);

    private static async Task WriteErrorAsync(
        HttpContext context,
        int statusCode,
        string code,
        string message,
        CancellationToken cancellationToken)
        => await AtriumApiResponseWriter.WriteFailureAsync(
            context,
            statusCode,
            code,
            message,
            cancellationToken: cancellationToken).ConfigureAwait(false);

    private sealed class PayloadTooLargeException : Exception;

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
                throw new PayloadTooLargeException();
            }

            base.SetLength(value);
        }

        private void EnsureAvailable(int count)
        {
            if (count < 0 || Position > maximumLength - count)
            {
                throw new PayloadTooLargeException();
            }
        }
    }
}
