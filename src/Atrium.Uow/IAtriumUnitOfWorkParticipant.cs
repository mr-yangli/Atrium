using System.Data;
using Atrium.Modularity;

namespace Atrium.Uow;

/// <summary>A store participant that a unit of work drives as one logical write.</summary>
/// <remarks>
/// Implementations must not commit independently when the unit of work is transactional; they write to
/// the store's ambient transaction and let the unit of work settle it. <see cref="RollbackAsync"/> discards
/// in-memory pending state so a settled batch cannot be saved again from a stale tracker.
/// </remarks>
public interface IAtriumUnitOfWorkParticipant
{
    /// <summary>Writes pending changes without committing the unit of work's transaction.</summary>
    ValueTask SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>Discards pending in-memory changes after a rollback.</summary>
    ValueTask RollbackAsync(CancellationToken cancellationToken);
}
