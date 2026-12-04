using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Atrium.MultiTenancy;

using Atrium.Conventions;
using Microsoft.Extensions.DependencyInjection;

namespace Atrium.AspNetCore.MultiTenancy;

/// <summary>
/// Reads a client supplied tenant candidate from the configured header or query string.
/// </summary>
/// <remarks>
/// The value is only a candidate: <see cref="ITenantResolver"/> rejects it unless the authenticated
/// subject is a verified member, and the contributor stays inactive while
/// <see cref="AtriumMultiTenancyOptions.AllowClientTenantSelection"/> is <see langword="false"/>.
/// </remarks>
[AtriumRegisterServices(Order = 10)]
public sealed class TenantRequestValueResolveContributor(
    IHttpContextAccessor httpContextAccessor,
    IOptions<AtriumMultiTenancyOptions> options,
    ITenantStore store) : ITenantResolveContributor
{
    /// <summary>Resolves a tenant from a header or query candidate, which the resolver only accepts for an authenticated member.</summary>
    public async ValueTask<TenantResolveOutcome> ResolveAsync(
        ITenantResolveContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var configured = options.Value;
        var httpRequest = httpContextAccessor.HttpContext?.Request;
        if (httpRequest is null || !configured.AllowClientTenantSelection)
        {
            return TenantResolveOutcome.NotHandled;
        }

        var header = httpRequest.Headers[configured.HeaderName];
        if (!StringValues.IsNullOrEmpty(header))
        {
            return await ResolveAsync(header, TenantResolveSource.Header, cancellationToken).ConfigureAwait(false);
        }

        var query = httpRequest.Query[configured.QueryStringKey];
        return StringValues.IsNullOrEmpty(query)
            ? TenantResolveOutcome.NotHandled
            : await ResolveAsync(query, TenantResolveSource.QueryString, cancellationToken).ConfigureAwait(false);
    }

    async ValueTask<TenantResolveOutcome> ResolveAsync(
        StringValues values,
        TenantResolveSource source,
        CancellationToken cancellationToken)
    {
        if (values.Count > 1)
        {
            // Two different tenant values in one request cannot both be honored.
            return TenantResolveOutcome.Unknown(source);
        }

        var tenant = await TenantCandidateResolver
            .ResolveAsync(store, values.ToString(), cancellationToken)
            .ConfigureAwait(false);

        return tenant is null
            ? TenantResolveOutcome.Unknown(source)
            : TenantResolveOutcome.Resolved(tenant, source);
    }
}
