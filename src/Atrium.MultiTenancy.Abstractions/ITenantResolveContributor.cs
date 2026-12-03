using Atrium.Conventions;
using Microsoft.Extensions.DependencyInjection;

namespace Atrium.MultiTenancy;

/// <summary>Contributes a tenant candidate during resolution.</summary>
/// <remarks>
/// Contributors run in registration order and the first outcome other than
/// <see cref="TenantResolveOutcomeKind.NotHandled"/> wins. A contributor must not promote untrusted
/// client input into a tenant; the pipeline validates those sources afterwards.
/// </remarks>
[AtriumCollectionContract(ServiceLifetime.Scoped)]
public interface ITenantResolveContributor
{
    /// <summary>Attempts to resolve a tenant for the current context.</summary>
    ValueTask<TenantResolveOutcome> ResolveAsync(ITenantResolveContext context, CancellationToken cancellationToken);
}
