using Atrium.Security;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Covers the ambient correlation identity, which the audit row, log scope, and later event causation all
/// have to agree on for one operation.
/// </summary>
public sealed class AtriumCorrelationIdTests
{
    [Fact]
    public void AnAbsentHeaderDoesNotDiscardTheEstablishedIdentity()
    {
        var provider = new AtriumCorrelationIdProvider();
        var created = provider.CorrelationId;
        Assert.Equal(created, provider.CorrelationId);

        // HTTP middleware calls Change with whatever the request carried, including nothing at all. Clearing
        // here would leave the earlier log entries and the audit row of one request with different ids.
        using (provider.Change(null))
        {
            Assert.Equal(created, provider.CorrelationId);
        }

        using (provider.Change("  "))
        {
            Assert.Equal(created, provider.CorrelationId);
        }
    }

    [Fact]
    public void AnExplicitIdentityIsUsedAndRestoredOnScopeExit()
    {
        var provider = new AtriumCorrelationIdProvider();
        var outer = provider.CorrelationId;

        using (provider.Change("corr-from-request"))
        {
            Assert.Equal("corr-from-request", provider.CorrelationId);

            using (provider.Change("  "))
            {
                Assert.Equal("corr-from-request", provider.CorrelationId);
            }
        }

        Assert.Equal(outer, provider.CorrelationId);
    }

    [Fact]
    public void DisposingAScopeTwiceRestoresOnce()
    {
        var provider = new AtriumCorrelationIdProvider();
        var outer = provider.CorrelationId;
        var scope = provider.Change("inner");

        scope.Dispose();
        scope.Dispose();

        Assert.Equal(outer, provider.CorrelationId);
    }
}
