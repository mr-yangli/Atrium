using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;

namespace Motte.AspNetCore;

/// <summary>
/// Applies <c>X-Forwarded-For</c> before anything in the pipeline reads the caller's address.
/// </summary>
/// <remarks>
/// Everything downstream trusts <c>Connection.RemoteIpAddress</c>: the rate limiter's partition key, the
/// idempotency partition for anonymous callers, the audit row's <c>RemoteIp</c>. Behind a reverse proxy those
/// are all the proxy's address without this step, which silently collapses every anonymous client into one
/// bucket — one shared rate-limit budget and one shared idempotency partition.
/// </remarks>
public sealed class ForwardedHeadersPipelineContributor : IMottePipelineContributor
{
    /// <inheritdoc />
    public int Order => MottePipelineOrder.ForwardedHeaders;

    /// <inheritdoc />
    public void Configure(MottePipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var settings = context.Options.ForwardedHeaders;
        if (settings is not { Enabled: true })
        {
            return;
        }

        if (!settings.TrustAnyProxy && settings.KnownProxies.Count == 0 && settings.KnownNetworks.Count == 0)
        {
            // Naming no peer means trusting every peer, which is the opposite of what the setting is for.
            throw new InvalidOperationException(
                "Motte:AspNetCore:ForwardedHeaders is enabled but names no KnownProxies or KnownNetworks. "
                + "Anyone could then claim any client address. Name the proxy, or set TrustAnyProxy for a "
                + "development host that has no proxy.");
        }

        // Built here rather than handed to a configure callback: ASP.NET Core takes the options instance, and
        // an empty KnownProxies/KnownNetworks list means "trust whoever connects", which is exactly the
        // condition the check above refuses.
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = settings.TrustSchemeAndHost
                ? ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost
                : ForwardedHeaders.XForwardedFor,
        };

        if (!settings.TrustAnyProxy)
        {
            // The BCL defaults the list to the loopback ranges, and a sidecar or an SSRF to the Kestrel port
            // arrives from there — so leaving them in place would let an unlisted peer set the address that
            // the rate limiter, the anonymous idempotency partition, and the audit row all key on. The
            // operator named the proxies; only those are peers.
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            foreach (var proxy in settings.KnownProxies)
            {
                options.KnownProxies.Add(System.Net.IPAddress.Parse(proxy));
            }

            foreach (var network in settings.KnownNetworks)
            {
                // ASP.NET Core wants "prefix/prefixLength", which is what the option documents. The
                // HttpOverrides types were replaced by the BCL ones, so those are what this builds.
                var parts = network.Split('/', 2);
                if (parts.Length != 2
                    || !System.Net.IPAddress.TryParse(parts[0], out var prefix)
                    || !int.TryParse(parts[1], System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out var length))
                {
                    throw new InvalidOperationException(
                        $"'{network}' is not a forwarded-header network. Write it as address/prefixLength, for example 10.0.0.0/8.");
                }

                options.KnownIPNetworks.Add(new System.Net.IPNetwork(prefix, length));
            }
        }

        context.Application.UseForwardedHeaders(options);
    }
}
