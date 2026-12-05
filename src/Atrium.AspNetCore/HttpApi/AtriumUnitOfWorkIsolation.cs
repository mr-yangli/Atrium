namespace Atrium.AspNetCore.HttpApi;

/// <summary>
/// The isolation level one endpoint asks for, overriding
/// <see cref="AtriumHttpApiOptions.IsolationLevel"/>.
/// </summary>
/// <remarks>
/// <para>
/// An enum of its own rather than <see cref="System.Data.IsolationLevel"/>: that type has no member for
/// "the host did not choose", and its numeric zero is not a valid level, so it cannot express the default
/// state an attribute argument needs. The values below match <c>System.Data.IsolationLevel</c> so the
/// mapping in <see cref="AtriumUnitOfWorkEndpointFilter"/> stays a plain cast.
/// </para>
/// <para>
/// Databases honor these differently — SQLite runs serialized regardless — so the framework records what was
/// asked and passes it down without emulating a level the store does not implement.
/// </para>
/// </remarks>
public enum AtriumUnitOfWorkIsolation
{
    /// <summary>Use the configured default. What an attribute carries when it does not name this property.</summary>
    Default = 0,

    /// <summary>See only committed data; another transaction may change a row between two reads.</summary>
    ReadCommitted = 1,

    /// <summary>See uncommitted data as well, for a read that must not block.</summary>
    ReadUncommitted = 2,

    /// <summary>Repeating a read inside the transaction returns the same rows.</summary>
    RepeatableRead = 3,

    /// <summary>Full serializability, the most expensive guarantee.</summary>
    Serializable = 4,

    /// <summary>Read the snapshot as of the start of the transaction.</summary>
    Snapshot = 5,
}
