using System.Net;
using System.Globalization;
using Atrium.MultiTenancy;
using Atrium.Security;
using Microsoft.AspNetCore.Http;

namespace Atrium.AspNetCore.Idempotency;

/// <summary>
/// Scopes an idempotency key to the subject who sent it, so one caller can never replay another's response.
/// </summary>
/// <remarks>
/// <para>
/// A key is chosen by the client, which makes the partition around it the only thing keeping two callers
/// apart: without one, a guessed or reused key would hand the stored response of a different user's request
/// to whoever presents the same key with the same body. An authenticated subject is therefore identified by
/// its verified identifier, inside its verified tenant.
/// </para>
/// <para>
/// An anonymous caller has no verified identifier, so the network origin stands in. Behind a proxy or a
/// shared address that groups several callers into one partition, which only makes a key collision between
/// them possible; it never lets one of them reach an authenticated subject's record. A deployment with
/// anonymous idempotent endpoints and a trusted client identifier should register its own
/// <see cref="IAtriumIdempotencyPartitionResolver"/>.
/// </para>
/// </remarks>
public sealed class AtriumPrincipalIdempotencyPartitionResolver(
    ICurrentUser currentUser,
    ICurrentTenant? currentTenant = null) : IAtriumIdempotencyPartitionResolver
{
    /// <summary>Returns <c>u:{subject}|t:{tenant}</c> for an authenticated subject, or the network origin otherwise.</summary>
    public ValueTask<string> ResolvePartitionAsync(HttpContext httpContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        cancellationToken.ThrowIfCancellationRequested();

        var tenant = currentTenant?.Id is { } tenantId
            ? tenantId.ToString(CultureInfo.InvariantCulture)
            : "host";
        if (currentUser.IsAuthenticated && currentUser.Id is { Length: > 0 } subject)
        {
            return ValueTask.FromResult($"u:{subject}|t:{tenant}");
        }

        // Never empty: some test servers and in-memory hosts report no peer, and an empty partition would be
        // rejected by the middleware as a misconfiguration.
        var origin = httpContext.Connection.RemoteIpAddress?.ToString() ?? IPAddress.None.ToString();
        return ValueTask.FromResult($"anonymous|t:{tenant}|ip:{origin}");
    }
}
