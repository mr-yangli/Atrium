using Atrium.MultiTenancy;
using Microsoft.AspNetCore.Builder;

namespace Atrium.AspNetCore;

/// <summary>
/// Adds tenant resolution whenever a tenant resolver is registered, after authentication.
/// </summary>
/// <remarks>
/// Two parts of the decision need the verified principal: the tenant claim of the token, and membership
/// validation of a header candidate. Running before authentication would let an unverified request pick a
/// tenant, so this position is not configurable.
/// </remarks>
public sealed class TenantResolutionPipelineContributor : IAtriumPipelineContributor
{
    /// <inheritdoc />
    public int Order => AtriumPipelineOrder.TenantResolution;

    /// <inheritdoc />
    public void Configure(AtriumPipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsEnabled(context.Options.UseTenantResolution, typeof(ITenantResolver)))
        {
            context.Application.UseAtriumTenantResolution();
        }
    }
}
