using System.Security.Claims;

namespace Atrium.Security;

/// <summary>Ambient execution principal holder for background and system work.</summary>
/// <remarks>
/// The claims identity is built when the principal is set, once, and travels with it in the flow. A
/// principal is set a handful of times in the life of a job, while identity facts are read for every
/// audited column and every permission check, so building the identity on each read was the wrong place to
/// pay for it.
/// </remarks>
internal sealed class AtriumExecutionContext : IAtriumExecutionContext
{
    static readonly AsyncLocal<FlowState?> Flow = new();

    /// <inheritdoc />
    public AtriumExecutionPrincipal? Principal => Flow.Value?.Principal;

    /// <inheritdoc />
    public ClaimsIdentity? Identity => Flow.Value?.Identity;

    /// <inheritdoc />
    public IDisposable Set(AtriumExecutionPrincipal? principal)
    {
        var previous = Flow.Value;
        if (Nullable.Equals(previous?.Principal, principal))
        {
            return NullScope.Instance;
        }

        Flow.Value = principal is { } value ? new FlowState(value, value.ToIdentity()) : null;
        return new ChangeScope(previous);
    }

    sealed record FlowState(AtriumExecutionPrincipal Principal, ClaimsIdentity Identity);

    sealed class ChangeScope : IDisposable
    {
        readonly FlowState? _previous;
        int _restored;

        public ChangeScope(FlowState? previous) => _previous = previous;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _restored, 1) != 0)
            {
                return;
            }

            Flow.Value = _previous;
        }
    }

    sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();

        public void Dispose()
        {
        }
    }
}
