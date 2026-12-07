using Motte.Conventions;
using Microsoft.Extensions.DependencyInjection;

namespace Motte.AuditLogging;

/// <summary>
/// Enriches an audit record with what only the caller's own layer knows.
/// </summary>
/// <remarks>
/// <para>
/// The writer can describe the request, the actor, and the entity changes it observed. It cannot know that a
/// particular order number is the business key of this operation, that a job ran under a named schedule, or
/// that a tenant labels itself differently from its key. Those facts come from the module, and before this
/// extension point existed the module had either to call
/// <see cref="IMotteAuditLogWriter.SetAction"/> and hope nothing else wanted the field, or write its own
/// audit table.
/// </para>
/// <para>
/// Contributors run in declared order, each inside its own guard: an audit trail that disappears because an
/// enrichment threw is the worse outcome, so a failure is logged and the remaining contributors and the write
/// continue. A contributor must not assume it runs last, and must not overwrite a value the application set
/// on purpose — filling what is still unset is the expected behavior.
/// </para>
/// </remarks>
[MotteCollectionContract(ServiceLifetime.Scoped)]
public interface IMotteAuditLogContributor
{
    /// <summary>
    /// Fills in the record before it is persisted.
    /// </summary>
    /// <param name="context">The record and the request it describes.</param>
    void Contribute(MotteAuditLogContributionContext context);
}
