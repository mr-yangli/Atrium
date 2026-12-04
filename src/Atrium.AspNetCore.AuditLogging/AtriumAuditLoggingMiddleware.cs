using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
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
        {            await next(context).ConfigureAwait(false);
            return;
        }

        var correlation = context.RequestServices.GetService<IAtriumCorrelationIdProvider>();
        using var scope = correlation?.Change(context.Request.Headers[CorrelationHeader]);

        var request = context.Request;
        var parameters = settings.CaptureRequestParameters
            ? await ReadParametersAsync(request).ConfigureAwait(false)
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
            if (parameters is not null)
            {
                writer.AddAction(new AtriumAuditActionInfo(
                    MethodName: $"{request.Method} {request.Path}",
                    ServiceName: context.GetEndpoint()?.DisplayName,
                    Parameters: parameters,
                    DurationMilliseconds: duration));
            }

            await CompleteAsync(writer, context, failure).ConfigureAwait(false);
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

    async Task<IReadOnlyDictionary<string, object?>?> ReadParametersAsync(HttpRequest request)
    {
        var parameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in request.Query)
        {
            parameters[pair.Key] = pair.Value.ToString();
        }

        if (request.HasJsonContentType() && request.ContentLength is null or > 0 && request.ContentLength < MaximumBufferedBytes)
        {
            var body = await ReadBodyAsync(request).ConfigureAwait(false);
            if (body is not null)
            {
                parameters["body"] = body;
            }
        }

        return parameters.Count == 0 ? null : parameters;
    }

    async Task<object?> ReadBodyAsync(HttpRequest request)
    {
        request.EnableBuffering();
        using var reader = new StreamReader(
            request.Body,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 4096,
            leaveOpen: true);
        var text = await reader.ReadToEndAsync(request.HttpContext.RequestAborted).ConfigureAwait(false);
        request.Body.Position = 0;

        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        // Parsed first so the redactor can mask credential-shaped members inside the body by their names.
        return TryParse(text, out var element) ? element : text;
    }

    static bool TryParse(string text, out JsonElement element)
    {
        try
        {
            using var document = JsonDocument.Parse(
                text,
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            element = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            element = default;
            return false;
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
