namespace Atrium.EventBus;

/// <summary>
/// A fact an aggregate reported while it was changed.
/// </summary>
/// <remarks>
/// A domain event is a same-process, same-transaction statement about what already happened inside an
/// aggregate. It is not an integration message: crossing a process boundary is a different contract with
/// its own versioning, persistence, and delivery guarantees.
/// </remarks>
public interface IAtriumDomainEvent;
