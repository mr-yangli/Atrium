using System.Globalization;
using Microsoft.Extensions.Options;
using Atrium.Security;

namespace Atrium.MultiTenancy;

/// <summary>Blocks client selected tenants until an identity layer supplies real membership data.</summary>
sealed class DenyAllTenantMemberValidator : ITenantMemberValidator
{
    public ValueTask<bool> IsMemberAsync(
        string? userId,
        long tenantId,
        CancellationToken cancellationToken) => ValueTask.FromResult(false);
}
