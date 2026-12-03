using System.Data;
using Atrium.Modularity;

namespace Atrium.Uow;

/// <summary>Opens and exposes the unit of work for the current scope.</summary>
/// <remarks>
/// A scope hosts at most one unit of work for its lifetime because it maps to one store session/connection.
/// Host code that needs a second independent transaction must create a second scope.
/// </remarks>
public interface IAtriumUnitOfWorkManager
{
    /// <summary>Gets the active unit of work, or <see langword="null"/> when none has been opened.</summary>
    IAtriumUnitOfWork? Current { get; }

    /// <summary>Opens a unit of work in the caller's synchronous execution frame.</summary>
    IAtriumUnitOfWork Begin(AtriumUnitOfWorkOptions? options = null);
}
