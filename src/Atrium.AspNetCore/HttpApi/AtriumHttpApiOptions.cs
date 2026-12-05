using System.Data;

namespace Atrium.AspNetCore.HttpApi;

/// <summary>
/// How generated application service endpoints behave.
/// </summary>
/// <remarks>
/// Bound from <c>Atrium:HttpApi</c>. The convention it controls is that every generated endpoint runs
/// inside a unit of work, so an application service that writes through several module contexts is atomic
/// without opening one itself; a method overrides it with <see cref="AtriumUnitOfWorkAttribute"/>.
/// </remarks>
public sealed class AtriumHttpApiOptions
{
    /// <summary>Configuration section this type is bound from.</summary>
    public const string SectionName = "Atrium:HttpApi";

    /// <summary>
    /// Gets or sets whether every generated endpoint runs inside a unit of work. Turn it off to keep the
    /// explicit model, where only a method marked with <see cref="AtriumUnitOfWorkAttribute"/> gets one.
    /// </summary>
    public bool UnitOfWorkEnabled { get; set; } = true;

    /// <summary>Gets or sets which of those endpoints are transactional. Defaults to writes only.</summary>
    public AtriumUnitOfWorkTransactionBehavior TransactionBehavior { get; set; } = AtriumUnitOfWorkTransactionBehavior.Auto;

    /// <summary>
    /// Gets or sets the isolation level requested for a transactional endpoint. Unspecified lets the store
    /// apply its own default; naming a level is a demand the driver refuses rather than a hint, so pin one
    /// only where the store is known to honor it.
    /// </summary>
    public IsolationLevel IsolationLevel { get; set; } = IsolationLevel.Unspecified;
}
