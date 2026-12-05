namespace Atrium.Authorization;

/// <summary>
/// Counts the grant changes a process has seen, so a checker can tell whether what it remembered is still
/// true.
/// </summary>
/// <remarks>
/// <para>
/// A checker remembers the granted set it resolved for a subject, because one request asks several
/// permission questions (the endpoint policy, then a check inside the service) and each one used to cost
/// two cache round trips. Memory is only safe if it can be told it is stale: an invalidator counts here,
/// and the next question anywhere resolves again. Other instances learn the same through the shared cache,
/// as before.
/// </para>
/// <para>
/// The count is process-wide rather than per flow on purpose. A flow-scoped mark would have to travel from
/// the method that changed the grants back up to the code that asks next, and an ambient value only
/// travels the other way: a mark written inside the awaited call is gone when the caller resumes.
/// </para>
/// </remarks>
public static class AtriumPermissionInvalidation
{
    static long _count;

    /// <summary>How many invalidations have happened since the process started.</summary>
    public static long Current => Interlocked.Read(ref _count);

    /// <summary>Records that what somebody is granted may have changed.</summary>
    public static void Invalidate() => Interlocked.Increment(ref _count);
}
