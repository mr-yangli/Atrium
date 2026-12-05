using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Atrium.AspNetCore.HttpApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Atrium.AuditLogging;
using Atrium.Security;

namespace Atrium.AspNetCore.AuditLogging;

/// <summary>
/// Records the HTTP side of an audited request: URL, method, status, duration, parameters, and the response
/// body when that is explicitly enabled.
/// </summary>
/// <remarks>
/// <para>
/// Place it after tenant resolution and authorization, so the actor and tenant on the row are the ones the
/// request actually ran under. Entity changes are written by <see cref="IAtriumAuditLogWriter"/> inside the
/// unit of work, so they commit with the data they describe; this middleware only adds the request side and
/// completes the row.
/// </para>
/// <para>
/// Bodies are read only for JSON and only up to a size cap: an audit middleware that buffered a large
/// upload would turn somebody else's request into a memory problem here.
/// </para>
/// </remarks>
public sealed class AtriumAuditLoggingMiddleware(
    RequestDelegate next,
    IOptions<AtriumAuditLoggingOptions> options,
    ILogger<AtriumAuditLoggingMiddleware>? logger)
{
    const string CorrelationHeader = "X-Correlation-Id";
    internal const int MaximumBufferedBytes = 1 << 20;

    readonly AtriumAuditLoggingOptions settings = options.Value;

    /// <summary>Runs the pipeline and records the request around it.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var writer = context.RequestServices.GetService<IAtriumAuditLogWriter>();
        if (writer is null || !settings.IsEnabled || IsExcluded(context))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var correlation = context.RequestServices.GetService<IAtriumCorrelationIdProvider>();
        using var scope = correlation?.Change(context.Request.Headers[CorrelationHeader]);

        var request = context.Request;
        var parameters = settings.CaptureRequestParameters
            ? await ReadParametersAsync(request, context.RequestAborted).ConfigureAwait(false)
            : null;
        ResponseCapture? capture = settings.CaptureResponses ? new ResponseCapture(context, settings) : null;
        var started = Stopwatch.GetTimestamp();
        Exception? failure = null;

        writer.BeginRequest(Describe(request, context));
        try
        {
            if (capture is not null)
            {
                context.Response.Body = capture;
            }

            await next(context).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure = exception;
            writer.AddError(exception);
            throw;
        }
        finally
        {
            if (capture is not null)
            {
                context.Response.Body = capture.Original;
            }

            var duration = (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            writer.SetResponse(capture?.Body, context.Response.ContentType);
            // A generated endpoint names the application service and method behind it, which is what an
            // investigator searches for; a hand-mapped endpoint is described by what is known about it.
            var service = context.GetEndpoint()?.Metadata.GetMetadata<AtriumApplicationServiceMetadata>();
            if (service is not null)
            {
                // The route is a poor search key and it moves; the service method behind it does not. Set only
                // when the application did not label the operation itself.
                writer.SetActionIfUnset($"{service.ServiceName}.{service.MethodName}");
            }

            if (parameters is not null || service is not null)
            {
                writer.AddAction(new AtriumAuditActionInfo(
                    MethodName: service?.MethodName ?? $"{request.Method} {request.Path}",
                    ServiceName: service?.ServiceName ?? context.GetEndpoint()?.DisplayName,
                    Parameters: parameters?.Values,
                    DurationMilliseconds: duration));
            }

            try
            {
                await CompleteAsync(writer, context, failure).ConfigureAwait(false);
            }
            finally
            {
                // The body element on the action row is only valid inside its document, so the document
                // outlives the write and is released whatever that write did.
                parameters?.Dispose();
            }
        }
    }

    async ValueTask CompleteAsync(IAtriumAuditLogWriter writer, HttpContext context, Exception? failure)
    {
        // An exception that escaped the pipeline becomes a 500 unless a handler already wrote a status.
        var status = failure is not null && context.Response.StatusCode < 400
            ? StatusCodes.Status500InternalServerError
            : context.Response.StatusCode;
        var result = ResultOf(status, failure);
        if (result == AtriumAuditResult.Success
            && !settings.IsEnabledForSafeRequests
            && IsSafe(context.Request.Method)
            && !writer.HasWrittenRows)
        {
            // A read that changed nothing is not worth a row; a read that did write must still be completed.
            return;
        }

        try
        {
            await writer.CompleteRequestAsync(
                result,
                status,
                failure is null ? null : DescribeFailure(failure),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception auditFailure) when (failure is not null)
        {
            // Never displace the operation's own exception with a secondary audit error.
            logger?.LogError(
                auditFailure,
                "Atrium audit completion failed for {Method} {Path}.",
                context.Request.Method,
                context.Request.Path);
        }
    }

    static string DescribeFailure(Exception failure)
        => failure.InnerException is { } inner
            ? $"{failure.GetType().Name}: {failure.Message} (inner {inner.GetType().Name}: {inner.Message})"
            : $"{failure.GetType().Name}: {failure.Message}";

    static string ResultOf(int status, Exception? failure) => failure is not null
        ? AtriumAuditResult.Failure
        : status switch
        {
            401 or 403 => AtriumAuditResult.Denied,
            >= 400 => AtriumAuditResult.Failure,
            _ => AtriumAuditResult.Success,
        };

    bool IsExcluded(HttpContext context)
        => context.GetEndpoint()?.Metadata.GetMetadata<DisableAtriumAuditingAttribute>() is not null
        || settings.IsUrlIgnored(context.Request.Path);

    static bool IsSafe(string method) => method is "GET" or "HEAD" or "OPTIONS";

    static AtriumAuditRequestInfo Describe(HttpRequest request, HttpContext context)
        => new(
            request.Method,
            request.QueryString.HasValue ? $"{request.Path}{request.QueryString}" : request.Path,
            ClientIpAddress: context.Connection.RemoteIpAddress?.ToString(),
            BrowserUserAgent: request.Headers.UserAgent.ToString());

    /// <returns>The request parameters, or null when it carried neither a query nor a body.</returns>
    static async Task<RequestParameters?> ReadParametersAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var parameters = new RequestParameters();
        foreach (var pair in request.Query)
        {
            parameters.Add(pair.Key, pair.Value.ToString());
        }

        if (request.HasJsonContentType() && request.ContentLength is null or > 0 and < MaximumBufferedBytes)
        {
            await ReadBodyAsync(request, parameters, cancellationToken).ConfigureAwait(false);
        }

        return parameters.HasValues ? parameters : null;
    }

    /// <summary>
    /// Reads the JSON body into a pooled buffer and parses it in place, leaving the body positioned at its
    /// start for the handler.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Reading the body into a string and cloning the parsed document decoded it into UTF-16 and then built
    /// the DOM a second time, for every audited request.
    /// </para>
    /// <para>
    /// The cap now also holds when the length is not announced: a chunked upload used to be read to its
    /// end before anything looked at the size.
    /// </para>
    /// </remarks>
    static async Task ReadBodyAsync(HttpRequest request, RequestParameters parameters, CancellationToken cancellationToken)
    {
        request.EnableBuffering();
        var body = request.Body;
        var position = body.Position;
        var buffer = ArrayPool<byte>.Shared.Rent((int)Math.Clamp(request.ContentLength ?? 0L, 1024L, MaximumBufferedBytes));
        JsonDocument? document = null;
        object? value = null;
        var borrowed = false;
        try
        {
            var total = 0;
            while (total != request.ContentLength)
            {
                if (total == buffer.Length)
                {
                    if (buffer.Length >= MaximumBufferedBytes)
                    {
                        // Too large to record. What remains is left for the handler to read or reject.
                        return;
                    }

                    var larger = ArrayPool<byte>.Shared.Rent(Math.Min(buffer.Length * 2, MaximumBufferedBytes));
                    buffer.AsSpan(0, total).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = larger;
                }

                var read = await body.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }

            var content = new ReadOnlySpan<byte>(buffer, 0, total);
            if (content.IsEmpty || content.IndexOfAnyExcept(" \t\r\n"u8) < 0)
            {
                return;
            }

            try
            {
                // Parsed rather than kept as text so the redactor can mask credential-shaped members by name.
                if (content.StartsWith("\xFF\xFE"u8) || content.StartsWith("\xFE\xFF"u8))
                {
                    // JSON is UTF-8 by definition. A UTF-16 body is decoded first instead of getting a
                    // second in-place parser for a case the specification does not even allow.
                    document = JsonDocument.Parse(DecodeUtf16(content), JsonOptions);
                }
                else
                {
                    var start = content.StartsWith("\xEF\xBB\xBF"u8) ? 3 : 0;
                    document = JsonDocument.Parse(new ReadOnlyMemory<byte>(buffer, start, total - start), JsonOptions);
                    borrowed = true;
                }

                value = document.RootElement;
            }
            catch (JsonException)
            {
                // Not JSON after all: kept as text so the row still shows what was sent.
                value = Encoding.UTF8.GetString(content);
            }
        }
        finally
        {
            body.Position = position;
            if (!borrowed)
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        parameters.Add("body", value);
        if (borrowed)
        {
            parameters.Borrow(buffer, document!);
        }
    }

    static string DecodeUtf16(ReadOnlySpan<byte> content)
        => content[0] == 0xFF
            ? Encoding.Unicode.GetString(content[2..])
            : Encoding.BigEndianUnicode.GetString(content[2..]);

    static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>
    /// The parameters recorded on the action row.
    /// </summary>
    /// <remarks>
    /// A UTF-8 body is parsed over the pooled buffer it was read into, so the body element is valid only
    /// while the document lives and the buffer belongs to this object until then: it is written to the row
    /// during completion and released right after, document first because the document reads the buffer.
    /// </remarks>
    sealed class RequestParameters : IDisposable
    {
        Dictionary<string, object?>? _values;
        byte[]? _buffer;
        JsonDocument? _document;

        /// <summary>Query values plus <c>body</c> when the request carried one.</summary>
        public IReadOnlyDictionary<string, object?>? Values => _values;

        /// <summary>Whether anything was collected at all.</summary>
        public bool HasValues => _values is not null;

        /// <summary>Adds one value, starting the collection on first use.</summary>
        public void Add(string name, object? value)
            => (_values ??= new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase))[name] = value;

        /// <summary>Takes over the pooled buffer that <paramref name="document"/> is parsed over.</summary>
        public void Borrow(byte[] buffer, JsonDocument document)
        {
            _buffer = buffer;
            _document = document;
        }

        /// <summary>Releases the body document and the buffer it borrows.</summary>
        public void Dispose()
        {
            _document?.Dispose();
            if (_buffer is not null)
            {
                ArrayPool<byte>.Shared.Return(_buffer);
            }
        }
    }

    /// <summary>Passes writes through to the real body while keeping a capped copy for the audit row.</summary>
    sealed class ResponseCapture(HttpContext context, AtriumAuditLoggingOptions settings) : Stream
    {
        readonly MemoryStream buffer = new();
        bool disabled;

        public Stream Original { get; } = context.Response.Body;

        public string? Body
            => disabled || buffer.Length == 0
                ? null
                : Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => Original.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => Original.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] source, int offset, int count)
        {
            Original.Write(source, offset, count);
            Hold(source, offset, count);
        }

        public override async Task WriteAsync(byte[] source, int offset, int count, CancellationToken cancellationToken)
        {
            await Original.WriteAsync(source, offset, count, cancellationToken).ConfigureAwait(false);
            Hold(source, offset, count);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
        {
            await Original.WriteAsync(source, cancellationToken).ConfigureAwait(false);
            if (Accepts(source.Length))
            {
                buffer.Write(source.Span);
            }
        }

        void Hold(byte[] source, int offset, int count)
        {
            if (Accepts(count))
            {
                buffer.Write(source, offset, count);
            }
        }

        bool Accepts(int incoming)
        {
            if (disabled)
            {
                return false;
            }

            // Decided on the first write, where the content type is finally known: a non-JSON or oversized
            // body is not copied at all, rather than copied and then thrown away.
            var response = context.Response;
            if (!settings.CapturesResponseFor(response.ContentType)
                || settings.IsResponseIgnored(context.Request.Path)
                || response.ContentLength > MaximumBufferedBytes
                || buffer.Length + incoming > MaximumBufferedBytes)
            {
                disabled = true;
                buffer.SetLength(0);
                return false;
            }

            return true;
        }
    }
}
