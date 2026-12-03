using Microsoft.Extensions.DependencyInjection;
using Atrium.Authorization;
using Atrium.Id;
using Atrium.MultiTenancy;
using Atrium.Results;

namespace Atrium.Identity;

/// <summary>
/// Confirms that a subject belongs to a tenant selected from untrusted request input.
/// </summary>
/// <remarks>
/// The check opens a short-lived scope with the candidate tenant applied, because a
/// <see cref="TenantStorageMode.DatabasePerTenant"/> tenant lives in another database: reading it through
/// the already-resolved session would query the wrong server. The scope ends before this method returns,
/// so a rejection leaves no tenant applied to the request.
/// </remarks>
public sealed class AtriumTenantMemberValidator(
    IServiceProvider services,
    ITenantStore tenantStore) : ITenantMemberValidator
{
    /// <inheritdoc />
    public async ValueTask<bool> IsMemberAsync(
        string? userId,
        long tenantId,
        CancellationToken cancellationToken)
    {
        if (userId is not { Length: > 0 }
            || !long.TryParse(userId, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var subjectId))
        {
            return false;
        }

        var tenant = await tenantStore.FindByIdAsync(tenantId, cancellationToken).ConfigureAwait(false);
        if (tenant is null)
        {
            return false;
        }

        using var scope = services.CreateScope();
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant))
        {
            var db = scope.ServiceProvider.GetRequiredService<AtriumIdentityDbContext>();
            var user = await db.Users
                .Where(candidate => candidate.Id == subjectId)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            return user is { IsEnabled: true };
        }
    }
}
