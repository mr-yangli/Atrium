using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Atrium.MultiTenancy;

using Atrium.Conventions;
using Microsoft.Extensions.DependencyInjection;

namespace Atrium.AspNetCore.MultiTenancy;

/// <summary>
/// Maps the request host onto a tenant through the trusted domain registrations.
/// </summary>
/// <remarks>
/// Only hosts listed in <see cref="AtriumMultiTenancyOptions.DomainMappings"/> are considered, so an
/// attacker controlled <c>Host</c> header cannot select a tenant.
/// </remarks>
[AtriumRegisterServices(Order = 0)]
public sealed class TenantDomainResolveContributor(
    IHttpContextAccessor httpContextAccessor,
    IOptions<AtriumMultiTenancyOptions> options,
    ITenantStore store,
    ILogger<TenantDomainResolveContributor> logger) : ITenantResolveContributor
{
    /// <summary>Resolves a tenant from a hostname registered in <c>DomainMappings</c>.</summary>
    public async ValueTask<TenantResolveOutcome> ResolveAsync(
        ITenantResolveContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var host = httpContextAccessor.HttpContext?.Request.Host.Host;
        if (string.IsNullOrEmpty(host))
        {
            return TenantResolveOutcome.NotHandled;
        }

        foreach (var mapping in options.Value.DomainMappings)
        {
            if (!string.Equals(mapping.Host, host, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var tenant = await store.FindByKeyAsync(mapping.TenantKey, cancellationToken).ConfigureAwait(false);
            if (tenant is not null)
            {
                return TenantResolveOutcome.Resolved(tenant, TenantResolveSource.Domain);
            }

            // Drift between a static mapping and a live tenant table has to be visible, and the request
            // must not be served in host scope just because the tenant disappeared.
            logger.LogWarning(
                "Domain mapping for host {Host} references tenant key {TenantKey}, which is not available.",
                host,
                mapping.TenantKey);
            return TenantResolveOutcome.Unknown(TenantResolveSource.Domain);
        }

        return TenantResolveOutcome.NotHandled;
    }
}
