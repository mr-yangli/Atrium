namespace Atrium.AspNetCore.HttpApi;

/// <summary>
/// Whether one endpoint's writes commit atomically, overriding
/// <see cref="AtriumHttpApiOptions.TransactionBehavior"/>.
/// </summary>
/// <remarks>
/// Declared as an enum rather than a <c>bool?</c> because an attribute argument cannot be a nullable value
/// type: <c>[AtriumUnitOfWork(IsTransactional = true)]</c> is rejected by the compiler (CS0655), so a
/// nullable knob would be an option nobody can set. <see cref="Inherited"/> is the "not declared" state.
/// </remarks>
public enum AtriumUnitOfWorkTransaction
{
    /// <summary>
    /// Follow the configured convention. What an attribute carries when it does not name this property,
    /// which is how a method that only sets <see cref="AtriumUnitOfWorkAttribute.CommitOnRejection"/>
    /// leaves transactionality alone.
    /// </summary>
    Inherited = 0,

    /// <summary>This endpoint commits atomically, whatever the global convention says.</summary>
    Enabled = 1,

    /// <summary>
    /// This endpoint does not. The unit of work still exists, so a write is saved once at the end; it is
    /// just not atomic with the audit rows describing it.
    /// </summary>
    Disabled = 2,
}
