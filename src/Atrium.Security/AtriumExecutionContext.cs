using System.Security.Claims;

namespace Atrium.Security;

/// <summary>Ambient execution principal holder for background and system work.</summary>
internal sealed class AtriumExecutionContext : IAtriumExecutionContext
{
    static readonly AsyncLocal<AtriumExecutionPrincipal?> FlowPrincipal = new();

    public AtriumExecutionPrincipal? Principal => FlowPrincipal.Value;

    public IDisposable Set(AtriumExecutionPrincipal? principal)
    {
        var previous = FlowPrincipal.Value;
        if (Nullable.Equals(previous, principal))
        {
            return NullScope.Instance;
        }

        FlowPrincipal.Value = principal;
        return new ChangeScope(previous);
    }

    sealed class ChangeScope : IDisposable
    {
        readonly AtriumExecutionPrincipal? _previous;
        int _restored;

        public ChangeScope(AtriumExecutionPrincipal? previous) => _previous = previous;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _restored, 1) != 0)
            {
                return;
            }

            FlowPrincipal.Value = _previous;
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
