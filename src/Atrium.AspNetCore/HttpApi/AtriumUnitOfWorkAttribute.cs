namespace Atrium.AspNetCore.HttpApi;

/// <summary>
/// Overrides the unit of work a generated application service endpoint runs in.
/// </summary>
/// <remarks>
/// <para>
/// By convention every generated endpoint runs inside one, and writes are transactional
/// (<see cref="AtriumHttpApiOptions"/>). Put this on a method, or on the service interface to cover all of
/// its methods, where that convention is wrong for the case at hand: a read that must see a consistent
/// snapshot, a write whose several steps are allowed to land separately, or an endpoint that must not be
/// wrapped at all.
/// </para>
/// <para>
/// <see cref="CommitOnRejection"/> exists for one specific shape. When the unit of work is transactional, an
/// exception rolls back everything the method wrote. That is right for a half-finished order, and wrong for a
/// refused sign-in: the failed-attempt counter and the lockout it produces are security facts that have to
/// survive the refusal, or an attacker simply tries again. An endpoint that records such a fact before
/// refusing sets this, and a refusal is then committed instead of rolled back. A server failure (5xx or an
/// unexpected exception) still rolls back, because nobody chose that outcome.
/// </para>
/// <para>
/// The tri-state knobs are enums, not nullables: the compiler refuses a nullable value type as an attribute
/// argument (CS0655), so <c>bool?</c> properties here would be options no consumer could set.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Interface, AllowMultiple = false, Inherited = false)]
public sealed class AtriumUnitOfWorkAttribute : Attribute
{
    /// <summary>
    /// Gets or sets whether this endpoint's writes are atomic with the audit rows describing them.
    /// <see cref="AtriumUnitOfWorkTransaction.Inherited"/> leaves it to
    /// <see cref="AtriumHttpApiOptions.TransactionBehavior"/>.
    /// </summary>
    public AtriumUnitOfWorkTransaction Transaction { get; init; } = AtriumUnitOfWorkTransaction.Inherited;

    /// <summary>
    /// Gets or sets whether the endpoint runs without a unit of work, even when the convention is on. The
    /// storage adapter then commits each save on its own, exactly as it would with no boundary at all.
    /// </summary>
    public bool IsDisabled { get; init; }

    /// <summary>
    /// Gets or sets whether a refusal keeps what was written before it. Off by default: a refused request
    /// usually has partial work that must disappear.
    /// </summary>
    public bool CommitOnRejection { get; init; }

    /// <summary>Gets or sets the isolation level for this endpoint. <see cref="AtriumUnitOfWorkIsolation.Default"/> uses the configured one.</summary>
    public AtriumUnitOfWorkIsolation Isolation { get; init; } = AtriumUnitOfWorkIsolation.Default;
}
