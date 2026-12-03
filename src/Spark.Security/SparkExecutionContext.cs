using System.Security.Claims;

namespace Spark.Security;

/// <summary>Ambient execution principal holder for background and system work.</summary>
internal sealed class SparkExecutionContext : ISparkExecutionContext
{
    static readonly AsyncLocal<SparkExecutionPrincipal?> FlowPrincipal = new();

    public SparkExecutionPrincipal? Principal => FlowPrincipal.Value;

    public IDisposable Set(SparkExecutionPrincipal? principal)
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
        readonly SparkExecutionPrincipal? _previous;
        int _restored;

        public ChangeScope(SparkExecutionPrincipal? previous) => _previous = previous;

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

/// <summary>
/// Current user for flows without an HTTP principal: anonymous unless host code set an execution
/// principal for this flow.
/// </summary>
/// <remarks>
/// A job that forgets to declare its principal reads as anonymous and therefore fails closed on
/// authorization, rather than continuing as whoever enqueued it.
/// </remarks>
internal sealed class AmbientCurrentUser(ISparkExecutionContext executionContext) : ICurrentUser
{
    static readonly ClaimsIdentity AnonymousIdentity = new();

    public string? Id => FindClaim(ClaimTypes.NameIdentifier);

    public string? UserName => FindClaim(ClaimTypes.Name);

    public bool IsAuthenticated => Principal is not null;

    public IEnumerable<Claim> Claims => Principal?.ToIdentity().Claims ?? [];

    public bool IsInRole(string role)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        return HasClaim(ClaimTypes.Role, role);
    }

    public string? FindClaim(string claimType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimType);
        var identity = Principal?.ToIdentity() ?? AnonymousIdentity;
        return identity.FindFirst(claimType)?.Value;
    }

    public bool HasClaim(string claimType, string? value = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimType);
        var identity = Principal?.ToIdentity() ?? AnonymousIdentity;
        foreach (var claim in identity.FindAll(claimType))
        {
            if (value is null || string.Equals(claim.Value, value, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    SparkExecutionPrincipal? Principal => executionContext.Principal;
}
