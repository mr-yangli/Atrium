using System.Globalization;
using Microsoft.Extensions.Options;
using Atrium.Security;

namespace Atrium.MultiTenancy;

/// <summary>
/// Resolves the tenant for the current operation and validates the candidate before it is applied.
/// </summary>
/// <remarks>
/// <para>Order of decision, which mirrors the trust model rather than convenience:</para>
/// <list type="number">
///   <item>Contributors run in registration order, so a trusted host mapping wins over client input.</item>
///   <item>The tenant claim of an authenticated principal is adopted only when the request selects none.</item>
///   <item>A claim and a selected tenant must agree; disagreement is rejected instead of re-scoped.</item>
///   <item>Header, query string, and route candidates require a verified membership of the subject.</item>
/// </list>
/// <para>
/// Rejection never falls back to the host scope. Silently widening a request to host data would turn a
/// stale client value into a larger visibility than the caller asked for, so the caller sees a denial.
/// </para>
/// </remarks>
public sealed class AtriumTenantResolver(
    IEnumerable<ITenantResolveContributor> contributors,
    ITenantStore store,
    ICurrentUser currentUser,
    ITenantMemberValidator memberValidator,
    TenantResolutionContext resolutionContext,
    IOptions<AtriumMultiTenancyOptions> options,
    IServiceProvider services) : ITenantResolver
{
    readonly ITenantResolveContributor[] _contributors = [.. contributors];

    public async ValueTask<TenantResolution> ResolveAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var outcome = await RunContributorsAsync(cancellationToken).ConfigureAwait(false);
        var claim = ReadTenantClaim();
        var resolution = outcome.Kind switch
        {
            TenantResolveOutcomeKind.NotHandled => await ResolveFromClaimAsync(claim, cancellationToken).ConfigureAwait(false),
            TenantResolveOutcomeKind.Host => claim.Present
                ? Rejected(
                    outcome.Source,
                    claim.Malformed
                        ? "The tenant claim is not a valid identifier."
                        : "The request selects the host scope, but the token is bound to a tenant.")
                : new TenantResolution(null, outcome.Source, IsValidated: true),
            TenantResolveOutcomeKind.Unknown => Rejected(
                outcome.Source,
                "The tenant selected by this request is unknown or disabled."),
            _ => await ValidateCandidateAsync(outcome, claim, cancellationToken).ConfigureAwait(false),
        };

        resolutionContext.Set(resolution);
        return resolution;
    }

    async ValueTask<TenantResolveOutcome> RunContributorsAsync(CancellationToken cancellationToken)
    {
        var context = new TenantResolveContext(services, cancellationToken);
        foreach (var contributor in _contributors)
        {
            var outcome = await contributor.ResolveAsync(context, cancellationToken).ConfigureAwait(false);
            if (outcome.Kind != TenantResolveOutcomeKind.NotHandled)
            {
                return outcome;
            }
        }

        return TenantResolveOutcome.NotHandled;
    }

    async ValueTask<TenantResolution> ResolveFromClaimAsync(ClaimTenant claim, CancellationToken cancellationToken)
    {
        if (claim.Malformed)
        {
            return Rejected(TenantResolveSource.Claim, "The tenant claim is not a valid identifier.");
        }

        if (claim.Id is not { } tenantId)
        {
            return new TenantResolution(null, TenantResolveSource.None, IsValidated: true);
        }

        var tenant = await store.FindByIdAsync(tenantId, cancellationToken).ConfigureAwait(false);
        return tenant is null
            ? Rejected(TenantResolveSource.Claim, "The tenant in the token is unknown or disabled.")
            : new TenantResolution(tenant, TenantResolveSource.Claim, IsValidated: true);
    }

    async ValueTask<TenantResolution> ValidateCandidateAsync(
        TenantResolveOutcome outcome,
        ClaimTenant claim,
        CancellationToken cancellationToken)
    {
        var candidate = outcome.Tenant!;
        if (claim.Malformed)
        {
            return Rejected(outcome.Source, "The tenant claim is not a valid identifier.");
        }

        if (claim.Id is { } claimTenantId)
        {
            // A token is scoped to the tenant it was issued for; a mismatch is a substitution attempt.
            return claimTenantId == candidate.Id
                ? new TenantResolution(candidate, outcome.Source, IsValidated: true)
                : Rejected(outcome.Source, "The requested tenant does not match the tenant of the token.");
        }

        if (!TenantResolveSources.RequiresMembershipCheck(outcome.Source))
        {
            return new TenantResolution(candidate, outcome.Source, IsValidated: true);
        }

        if (!currentUser.IsAuthenticated || currentUser.Id is not { } userId)
        {
            return Rejected(outcome.Source, "A client selected tenant requires an authenticated subject.");
        }

        return await memberValidator.IsMemberAsync(userId, candidate.Id, cancellationToken).ConfigureAwait(false)
            ? new TenantResolution(candidate, outcome.Source, IsValidated: true)
            : Rejected(outcome.Source, "The subject is not a member of the requested tenant.");
    }

    ClaimTenant ReadTenantClaim()
    {
        if (!options.Value.ResolveFromUserClaim || !currentUser.IsAuthenticated)
        {
            return default;
        }

        var value = currentUser.FindClaim(AtriumTenantClaimTypes.TenantId);
        if (string.IsNullOrWhiteSpace(value))
        {
            return default;
        }

        return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tenantId)
            ? new ClaimTenant(Present: true, tenantId, Malformed: false)
            : new ClaimTenant(Present: true, null, Malformed: true);
    }

    static TenantResolution Rejected(TenantResolveSource source, string reason)
        => new(null, source, IsValidated: false, reason);

    readonly record struct ClaimTenant(bool Present, long? Id, bool Malformed);
}

/// <summary>Blocks client selected tenants until an identity layer supplies real membership data.</summary>
sealed class DenyAllTenantMemberValidator : ITenantMemberValidator
{
    public ValueTask<bool> IsMemberAsync(
        string? userId,
        long tenantId,
        CancellationToken cancellationToken) => ValueTask.FromResult(false);
}

internal sealed record TenantResolveContext(IServiceProvider Services, CancellationToken CancellationToken)
    : ITenantResolveContext;
