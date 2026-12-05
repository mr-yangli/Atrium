using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Atrium.AspNetCore.Http;
using Atrium.AspNetCore.HttpApi;

namespace Atrium.AspNetCore.RateLimiting;

/// <summary>Registers ASP.NET Core rate-limit policies with Atrium's standard rejection response.</summary>
public static class AtriumRateLimitingServiceCollectionExtensions
{
    /// <summary>
    /// Registers one or more ASP.NET Core rate-limit policies. Policy partition keys must be derived
    /// from trusted request state and should have bounded cardinality.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">A callback that configures built-in ASP.NET Core rate-limit policies.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddAtriumRateLimiting(
        this IServiceCollection services,
        Action<RateLimiterOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddRateLimiter(options =>
        {
            configure(options);
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = WriteRateLimitResponseAsync;
        });

        // Tells the pipeline this host opted in, which the limiter's own registrations cannot express.
        services.TryAddSingleton<AtriumRateLimitingAnchor>();
        return services;
    }

    /// <summary>
    /// Adds an ASP.NET Core fixed-window policy. The partition resolver should use verified identity,
    /// tenant, endpoint, or network state rather than untrusted request values.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="policyName">The policy name referenced by <see cref="AtriumRateLimitAttribute"/>.</param>
    /// <param name="partitionKeyResolver">Returns a bounded, trusted partition key for the request.</param>
    /// <param name="permitLimit">The number of permitted requests in each window.</param>
    /// <param name="window">The fixed-window duration.</param>
    /// <param name="queueLimit">The maximum number of queued requests; defaults to zero.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddAtriumFixedWindowRateLimitPolicy(
        this IServiceCollection services,
        string policyName,
        Func<HttpContext, string> partitionKeyResolver,
        int permitLimit,
        TimeSpan window,
        int queueLimit = 0)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(policyName);
        ArgumentNullException.ThrowIfNull(partitionKeyResolver);
        ArgumentOutOfRangeException.ThrowIfLessThan(permitLimit, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(window, TimeSpan.FromMilliseconds(1));
        ArgumentOutOfRangeException.ThrowIfNegative(queueLimit);

        return services.AddAtriumRateLimiting(options =>
            options.AddPolicy(policyName, httpContext =>
            {
                var partitionKey = partitionKeyResolver(httpContext);
                if (string.IsNullOrWhiteSpace(partitionKey)
                    || partitionKey.Length > 256
                    || partitionKey.Any(char.IsControl))
                {
                    throw new InvalidOperationException(
                        $"The partition resolver for rate-limit policy '{policyName}' returned a key outside supported bounds.");
                }

                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        AutoReplenishment = true,
                        PermitLimit = permitLimit,
                        Window = window,
                        QueueLimit = queueLimit,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst
                    });
            }));
    }

    private static async ValueTask WriteRateLimitResponseAsync(
        OnRejectedContext context,
        CancellationToken cancellationToken)
    {
        string? retryAfterHeader = null;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            && retryAfter > TimeSpan.Zero)
        {
            retryAfterHeader = Math.Max(1L, (long)Math.Ceiling(retryAfter.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
        }

        await AtriumApiResponseWriter.WriteFailureAsync(
            context.HttpContext,
            StatusCodes.Status429TooManyRequests,
            "RateLimit.Exceeded",
            "Too many requests. Please try again later.",
            cancellationToken: cancellationToken,
            configureHeaders: retryAfterHeader is null
                ? null
                : headers => headers.RetryAfter = retryAfterHeader).ConfigureAwait(false);
    }
}
