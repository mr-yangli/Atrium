using Motte.MultiTenancy;
using Microsoft.AspNetCore.Builder;

namespace Motte.AspNetCore;

/// <summary>
/// Adds tenant resolution whenever a tenant resolver is registered, after authentication.
/// </summary>
/// <remarks>
/// Two parts of the decision need the verified principal: the tenant claim of the token, and membership
/// validation of a header candidate. Running before authentication would let an unverified request pick a
/// tenant, so this position is not configurable.
/// </remarks>
public sealed class TenantResolutionPipelineContributor : IMottePipelineContributor
{
    /// <inheritdoc />
    public int Order => MottePipelineOrder.TenantResolution;

    /// <inheritdoc />
    public void Configure(MottePipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsEnabled(context.Options.UseTenantResolution, typeof(ITenantResolver)))
        {
            context.Application.UseMotteTenantResolution();
        }
    }
}
