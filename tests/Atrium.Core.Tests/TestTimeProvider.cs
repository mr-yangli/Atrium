namespace Atrium.Core.Tests;

/// <summary>Controllable clock for lifetime, expiry, and token validation tests.</summary>
sealed class TestTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    DateTimeOffset _utcNow = utcNow;

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan duration) => _utcNow = _utcNow.Add(duration);

    public void Set(DateTimeOffset value) => _utcNow = value;
}
