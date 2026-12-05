namespace Atrium.AuditLogging;

/// <summary>
/// What a contributor is handed: the record on its way to the store, plus the request it belongs to.
/// </summary>
/// <remarks>
/// The record is the same object the writer will persist, so an assignment here is the stored value. It is
/// already truncated and redacted for the fields the writer owns; a contributor writing
/// <see cref="AtriumAuditLogRecord.ExtraProperties"/> is responsible for keeping secrets out of it — the
/// value-name redactor does not know the names a module invents.
/// </remarks>
/// <param name="Services">The scope's services, for a contributor that needs a store or a resolver.</param>
/// <param name="Record">The audit record being built. Mutate it here.</param>
/// <param name="Request">The captured HTTP details, or <see langword="null"/> for a non-HTTP operation.</param>
public readonly record struct AtriumAuditLogContributionContext(
    IServiceProvider Services,
    AtriumAuditLogRecord Record,
    AtriumAuditRequestInfo? Request);
