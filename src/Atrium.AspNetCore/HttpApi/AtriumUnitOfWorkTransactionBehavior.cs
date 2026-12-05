namespace Atrium.AspNetCore.HttpApi;

/// <summary>
/// When a generated application service endpoint runs inside a transaction.
/// </summary>
public enum AtriumUnitOfWorkTransactionBehavior
{
    /// <summary>
    /// Writes (anything other than GET, HEAD, or OPTIONS) are transactional and reads are not. A read has
    /// nothing to roll back, and opening a transaction for it would only hold a connection for the length
    /// of the request.
    /// </summary>
    Auto = 0,

    /// <summary>Every endpoint is transactional, including reads.</summary>
    Enabled = 1,

    /// <summary>
    /// No endpoint is transactional unless it says so with <see cref="AtriumUnitOfWorkAttribute"/>. The
    /// unit of work still exists, so a write is saved once at the end; it is just not atomic with the
    /// audit rows that describe it.
    /// </summary>
    Disabled = 2,
}
